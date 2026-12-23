#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using OpenRA.Graphics;
using OpenRA.Mods.Cnc.FileFormats;
using OpenRA.Traits;

namespace OpenRA.Mods.Cnc.Traits
{
	[TraitLocation(SystemActors.World | SystemActors.EditorWorld)]
	public class VoxelShadePaletteInfo : TraitInfo
	{
		[Desc("Register the original Red Alert 2 voxels.vpl shade table. Every shade row holds the " +
			"voxels' colour for that shade; with the table disabled the rows are the base palette, " +
			"so voxels keep the smooth OpenRA lighting.")]
		public readonly bool Enabled = false;

		[Desc("Filename of the shade table.")]
		public readonly string Filename = "bits/voxels.vpl";

		[Desc("Palette whose colours the shade rows are baked from. The house colours in it are " +
			"replaced by the actor's own remapped palette, so team colours still follow the player.")]
		public readonly string BasePalette = "player";

		[Desc("Prefix of the registered palette names.")]
		public readonly string Name = "voxelshade";

		[Desc("Number of shade rows to register.")]
		public readonly int Sections = 32;

		[Desc("Voxels are drawn at 1/ratio resolution and sampled back up, which gives the " +
			"original's blocky 2x2 pixel voxels. 1 renders them at full resolution.")]
		public readonly float PixelRatio = 2;

		public override object Create(ActorInitializer init) { return new VoxelShadePalette(this); }
	}

	public class VoxelShadePalette : ILoadsPalettes
	{
		readonly VoxelShadePaletteInfo info;

		public VoxelShadePalette(VoxelShadePaletteInfo info) { this.info = info; }

		public void LoadPalettes(WorldRenderer wr)
		{
			if (info.Sections < 2)
				throw new InvalidOperationException("VoxelShadePalette needs at least two sections.");

			VplReader vpl = null;
			if (info.Enabled)
			{
				// The mod ships its own copy; fall back to the one inside the game's mixes.
				var names = new[] { info.Filename, "voxels.vpl" };
				foreach (var name in names)
				{
					try
					{
						using (var s = wr.World.Map.Open(name))
							vpl = new VplReader(s);
						break;
					}
					catch (Exception) { /* try the next name */ }
				}

				if (vpl == null)
					throw new InvalidOperationException($"VoxelShadePalette could not open {string.Join(" or ", names)}.");
			}

			// Baked from the base palette; if the mod has no such palette, use the one
			// shipped inside the table file.
			IPalette basePal = null;
			if (vpl != null)
			{
				try { basePal = wr.Palette(info.BasePalette).Palette; }
				catch (Exception)
				{
					basePal = new ImmutablePalette(new MemoryStream(vpl.EmbeddedPalette), Array.Empty<int>(), Array.Empty<int>());
				}
			}

			for (var i = 0; i < info.Sections; i++)
			{
				var data = new uint[Palette.Size];
				for (var j = 0; j < Palette.Size; j++)
				{
					// A row holds the voxels' final base colour, with the index the table mapped
					// them to in the alpha channel. The house colours (the table keeps those inside
					// 16..31) are swapped for the actor's own remapped ramp by the shader, so one
					// palette lookup per pixel is enough - and no index is ever fed back into it,
					// which would otherwise hit the palette's unused magenta block.
					// The empty voxel (input index 0) is what the slice plane quads sample along
					// every face, and the table maps it to 205 - inside the unused magenta block
					// (204-239) of the unit palettes. It has to stay transparent like it is in the
					// palette, or those quads paint bright magenta over the whole tank.
					var index = vpl != null ? vpl.Lookup(i, (byte)j) : (byte)j;
					var opaque = basePal != null && j != 0 && (basePal[index] >> 24) != 0;
					data[j] = opaque
						? (basePal[index] & 0x00FFFFFF) | ((uint)index << 24)
						: 0u;
				}

				// Colours: keep them out of the palette modifiers, which would overwrite the
				// mapped index that the colour carries in its alpha channel.
				wr.AddPalette(info.Name + i, new ImmutablePalette(data));
			}

			// The rows are registered in order, so a shade's row is the row of shade 0 plus
			// shade * pitch. The references, not the coordinates, are handed over: palettes
			// registered after this one move the rows, so the shader must ask per draw.
			Game.Renderer.WorldModelRenderer.SetVoxelShading(
				vpl != null ? wr.Palette(info.Name + 0) : null,
				vpl != null ? wr.Palette(info.Name + 1) : null);
			Game.Renderer.WorldModelRenderer.SetVoxelPixelation(vpl != null ? info.PixelRatio : 1);
		}
	}
}
