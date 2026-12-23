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
using System.Collections.Generic;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[TraitLocation(SystemActors.World | SystemActors.EditorWorld)]
	public sealed class RA2PaletteFromFileInfo : TraitInfo, ITilesetSpecificPaletteInfo
	{
		[PaletteDefinition]
		[FieldLoader.Require]
		public readonly string Name = null;
		[FieldLoader.Require]
		public readonly string Filename = null;
		public readonly string Tileset = null;
		public readonly bool Enabled = true;
		public readonly int[] TransparentIndex = { 0 };
		public readonly int[] ShadowIndex = Array.Empty<int>();
		public readonly bool AllowModifiers = true;
		string ITilesetSpecificPaletteInfo.Tileset => Tileset;
		public override object Create(ActorInitializer init) => new RA2PaletteFromFile(init.World, this);
	}

	public sealed class RA2PaletteFromFile : ILoadsPalettes, IProvidesAssetBrowserPalettes
	{
		readonly World world;
		readonly RA2PaletteFromFileInfo info;
		public RA2PaletteFromFile(World world, RA2PaletteFromFileInfo info) { this.world = world; this.info = info; }
		bool MatchesTileset => info.Tileset == null || string.Equals(info.Tileset, world.Map.Tileset, StringComparison.InvariantCultureIgnoreCase);
		public void LoadPalettes(WorldRenderer wr)
		{
			if (!MatchesTileset)
				return;
			var palette = new ImmutablePalette(world.Map.Open(info.Filename), info.TransparentIndex, info.ShadowIndex);
			if (info.Enabled)
				palette = new ImmutablePalette(palette, new RA2VgaPrecision());
			palette = RA2FlatLighting.ConvertTerrain(world, info.Name, palette);
			wr.AddPalette(info.Name, palette, info.AllowModifiers);
		}
		public IEnumerable<string> PaletteNames
		{
			get { if (MatchesTileset) yield return info.Name; }
		}
	}

	public sealed class RA2VgaPrecision : IPaletteRemap
	{
		// Undo OpenRA's replicated low bits: RA2 1.006 loads channel << 2.
		public Color GetRemappedColor(Color original, int index) => Color.FromArgb(
			original.A, original.R & 252, original.G & 252, original.B & 252);
	}
}
