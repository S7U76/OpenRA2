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
using OpenRA;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[TraitLocation(SystemActors.World)]
	public sealed class RA2FlatLightingInfo : TraitInfo, Requires<RA2NativePlayerColorPaletteInfo>, IRulesetLoaded
	{
		public readonly bool Enabled = false;
		public void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			// Preserve per-map [Lighting] values (Intensity, HeightStep, RedTint, GreenTint, BlueTint).
			// Neutral maps already default to Intensity=1, HeightStep=0, RGB=(1,1,1) in TerrainLightingInfo,
			// so RA2ShadeRemap provides the neutral RGB565 baseline while campaign/tinted maps keep their
			// original atmosphere, ambient darkness, and elevation shading.
		}

		public override object Create(ActorInitializer init) => new RA2FlatLighting(init.World, this);
	}

	// Fixed neutral shade rows provide the mod baseline; local/effect lighting keeps its existing path.
	public sealed class RA2FlatLighting : IWorldLoaded, ILoadsPlayerPalettes
	{
		readonly World world;
		readonly RA2FlatLightingInfo info;
		readonly Dictionary<(string Name, bool ExtraLight), PaletteReference> palettes = new();
		public bool Active { get; private set; }
		public RA2FlatLighting(World world, RA2FlatLightingInfo info) { this.world = world; this.info = info; }

		void IWorldLoaded.WorldLoaded(World w, WorldRenderer wr)
		{
			if (!info.Enabled) return;
			if (!world.WorldActor.Info.TraitInfo<RA2NativePlayerColorPaletteInfo>().Enabled)
				throw new InvalidOperationException("RA2FlatLighting requires RA2NativePlayerColorPalette to be enabled.");
			Active = true;
		}

		public static ImmutablePalette ConvertTerrain(World world, string name, ImmutablePalette source)
		{
			var enabled = world.WorldActor.Info.TraitInfoOrDefault<RA2FlatLightingInfo>()?.Enabled ?? false;
			return (name == "terrain" || name == "resource") && enabled
				? new ImmutablePalette(source, new RA2ShadeRemap(source, false, 26))
				: source;
		}

		void ILoadsPlayerPalettes.LoadPlayerPalettes(WorldRenderer wr, string playerName, Color color, bool replaceExisting)
		{
			if (!info.Enabled) return;
			if (replaceExisting) throw new InvalidOperationException("RA2FlatLighting does not support replacing existing player palettes.");
			var name = "player" + playerName;
			var source = wr.Palette(name).Palette;
			foreach (var extra in new[] { false, true })
			{
				var nativeName = name + (extra ? "-ra2-native-unit" : "-ra2-native-building");
				wr.AddPalette(nativeName, new ImmutablePalette(source, new RA2ShadeRemap(source, true, extra ? 31 : 26)), true);
				palettes.Add((name, extra), wr.Palette(nativeName));
			}
		}

		public bool TryGetPalette(string name, bool extraLight, out PaletteReference palette) => palettes.TryGetValue((name, extraLight), out palette);
	}

	internal sealed class RA2ShadeRemap : IPaletteRemap
	{
		readonly ushort[] shades;
		readonly int row;
		public RA2ShadeRemap(IPalette source, bool unitMask, int row)
		{
			this.row = row;
			var rgb = new byte[768];
			for (var index = 0; index < 256; index++)
			{
				var c = source.GetColor(index);
				rgb[index * 3] = c.R; rgb[index * 3 + 1] = c.G; rgb[index * 3 + 2] = c.B;
			}
			shades = RA2LightConvert.Build(rgb, 53, 1000, 1000, 1000, unitMask);
		}
		public Color GetRemappedColor(Color original, int index)
		{
			var rgb = RA2LightConvert.Expand(shades[row * 256 + index]);
			return Color.FromArgb(original.A, rgb.Red, rgb.Green, rgb.Blue);
		}
	}

	public sealed class RA2UnitLightInfo : TraitInfo
	{
		public readonly bool ExtraLight = true;
		public override object Create(ActorInitializer init) => new RA2UnitLight(init.Self, this);
	}

	public sealed class RA2UnitLight : IRenderModifier
	{
		readonly RA2FlatLighting lighting;
		readonly bool extraLight;
		public RA2UnitLight(Actor self, RA2UnitLightInfo info) { lighting = self.World.WorldActor.TraitOrDefault<RA2FlatLighting>(); extraLight = info.ExtraLight; }
		IEnumerable<IRenderable> IRenderModifier.ModifyRender(Actor self, WorldRenderer wr, IEnumerable<IRenderable> renderables) =>
			lighting == null || !lighting.Active ? renderables : Apply(renderables);
		IEnumerable<IRenderable> Apply(IEnumerable<IRenderable> renderables)
		{
			foreach (var renderable in renderables)
				if (renderable is IPalettedRenderable p && p.Palette != null && lighting.TryGetPalette(p.Palette.Name, extraLight, out var palette))
					yield return p.WithPalette(palette);
				else
					yield return renderable;
		}
		IEnumerable<Rectangle> IRenderModifier.ModifyScreenBounds(Actor self, WorldRenderer wr, IEnumerable<Rectangle> bounds) => bounds;
	}
}
