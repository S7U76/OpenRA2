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
using OpenRA.Effects;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[TraitLocation(SystemActors.World | SystemActors.EditorWorld)]
	[Desc("Exact RA2 ResourceRenderer: uniform #AAAA82 minimap color for Ore & Gems (uniform radar color) and OreTwinkle sparkles.")]
	public sealed class RA2ResourceRendererInfo : ResourceRendererInfo
	{
		[Desc("Minimap radar color for all Ore & Gems cells (#AAAA82).")]
		public readonly Color RadarColor = Color.FromArgb(0xAA, 0xAA, 0x82);

		[Desc("Sparkle animation image (rules.ini OreTwinkle=TWNK1).")]
		public readonly string TwinkleImage = "twnk1";

		[SequenceReference(nameof(TwinkleImage), allowNullImage: true)]
		public readonly string TwinkleSequence = "idle";

		[PaletteReference]
		public readonly string TwinklePalette = "effect";

		[Desc("1 in N chance per resource cell to spawn a persistent twinkle (rules.ini OreTwinkleChance=30).")]
		public readonly int TwinkleChance = 30;

		[Desc("Minimum delay in milliseconds between twinkles (art.ini RandomLoopDelay=120 at 15fps -> 8000ms).")]
		public readonly int TwinkleDelayMinMs = 8000;

		[Desc("Maximum delay in milliseconds between twinkles (art.ini RandomLoopDelay=300 at 15fps -> 20000ms).")]
		public readonly int TwinkleDelayMaxMs = 20000;

		public override object Create(ActorInitializer init) => new RA2ResourceRenderer(init.Self, this);
	}

	public sealed class RA2ResourceRenderer : ResourceRenderer, IRadarTerrainLayer
	{
		readonly RA2ResourceRendererInfo ra2Info;

		public RA2ResourceRenderer(Actor self, RA2ResourceRendererInfo info)
			: base(self, info)
		{
			ra2Info = info;
		}

		protected override void WorldLoaded(OpenRA.World w, WorldRenderer wr)
		{
			base.WorldLoaded(w, wr);

			if (w.Type == WorldType.Regular
				&& !string.IsNullOrEmpty(ra2Info.TwinkleImage)
				&& !string.IsNullOrEmpty(ra2Info.TwinkleSequence)
				&& ra2Info.TwinkleChance > 0
				&& w.Map.Sequences.HasSequence(ra2Info.TwinkleImage, ra2Info.TwinkleSequence))
			{
				foreach (var cell in w.Map.AllCells)
				{
					if (RenderContents[cell].Density <= 0)
						continue;

					if (w.LocalRandom.Next(ra2Info.TwinkleChance) != 0)
						continue;

					var effect = new OreTwinkleEffect(
						w, ResourceLayer, cell,
						ra2Info.TwinkleImage, ra2Info.TwinkleSequence, ra2Info.TwinklePalette,
						ra2Info.TwinkleDelayMinMs, ra2Info.TwinkleDelayMaxMs);
					w.AddFrameEndTask(world => world.Add(effect));
				}
			}
		}

		// Exact RA2 CellClass::Get_Radar_Color:
		// All TIB01..20 (Ore) and GEM01..12 (Gems) overlays have Tiberium=yes and CellAnim=NULL,
		// so classic RA2 ALWAYS takes the Is_Tiberium != -1 path at and writes
		// solid RGB(0xAA, 0xAA, 0x82) (#AAAA82) to both left and right minimap pixels of the cell,
		// regardless of density stage or tileset.
		bool IRadarTerrainLayer.TryGetTerrainColorPair(MPos uv, out (Color Left, Color Right) value)
		{
			var content = RenderContents[uv];
			if (content.Type == null || content.Density <= 0)
			{
				value = default;
				return false;
			}

			value = (ra2Info.RadarColor, ra2Info.RadarColor);
			return true;
		}

		sealed class OreTwinkleEffect : IEffect, ISpatiallyPartitionable
		{
			readonly OpenRA.World world;
			readonly IResourceLayer resourceLayer;
			readonly CPos cell;
			readonly WPos pos;
			readonly string sequence;
			readonly string palette;
			readonly int delayMinMs;
			readonly int delayMaxMs;
			readonly Animation anim;

			bool registered;
			bool playing;
			long nextPlayAt;

			public OreTwinkleEffect(
				OpenRA.World world, IResourceLayer resourceLayer, CPos cell,
				string image, string sequence, string palette,
				int delayMinMs, int delayMaxMs)
			{
				this.world = world;
				this.resourceLayer = resourceLayer;
				this.cell = cell;
				pos = world.Map.CenterOfCell(cell);
				this.sequence = sequence;
				this.palette = palette;
				this.delayMinMs = delayMinMs;
				this.delayMaxMs = Math.Max(delayMinMs, delayMaxMs);
				anim = new Animation(world, image);
				anim.Play(sequence);
				nextPlayAt = Game.RunTime + world.LocalRandom.Next(0, this.delayMaxMs + 1);
			}

			public void Tick(OpenRA.World w)
			{
				if (!registered)
				{
					w.ScreenMap.Add(this, pos, anim.Image);
					registered = true;
				}

				if (playing)
				{
					anim.Tick();
					return;
				}

				var now = Game.RunTime;
				if (now < nextPlayAt)
					return;

				if (resourceLayer.GetResource(cell).Density <= 0)
				{
					nextPlayAt = now + w.LocalRandom.Next(delayMinMs, delayMaxMs + 1);
					return;
				}

				playing = true;
				anim.PlayThen(sequence, () =>
				{
					playing = false;
					nextPlayAt = Game.RunTime + w.LocalRandom.Next(delayMinMs, delayMaxMs + 1);
				});
			}

			public IEnumerable<IRenderable> Render(WorldRenderer wr)
			{
				if (!playing || world.FogObscures(pos) || resourceLayer.GetResource(cell).Density <= 0)
					return SpriteRenderable.None;

				return anim.Render(pos, wr.Palette(palette));
			}
		}
	}

	[Desc("Overrides the actor's minimap radar color to a fixed RGB value (used e.g. for Ore Drills classic RA2 #C8C8A0).")]
	public sealed class RA2RadarColorInfo : TraitInfo
	{
		public readonly Color Color = Color.FromArgb(0xC8, 0xC8, 0xA0);

		public override object Create(ActorInitializer init) => new RA2RadarColor(this);
	}

	public sealed class RA2RadarColor : IRadarColorModifier
	{
		readonly RA2RadarColorInfo info;

		public RA2RadarColor(RA2RadarColorInfo info)
		{
			this.info = info;
		}

		public Color RadarColorOverride(Actor self, Color color) => info.Color;
	}

	[TraitLocation(SystemActors.World | SystemActors.EditorWorld)]
	[Desc("Applies classic RA2 50% terrain darkening on the in-game radar so resources and actors stand out clearly.")]
	public sealed class RA2RadarTerrainShadingInfo : TraitInfo
	{
		[Desc("Multiplier applied to base terrain RGB values on the in-game radar (0.5 matches classic RA2).")]
		public readonly float Brightness = 0.5f;

		public override object Create(ActorInitializer init) => new RA2RadarTerrainShading(init.Self, this);
	}

	public sealed class RA2RadarTerrainShading : IRadarTerrainLayer
	{
		readonly Map map;
		readonly RA2RadarTerrainShadingInfo info;

		event Action<CPos> IRadarTerrainLayer.CellEntryChanged
		{
			add { }
			remove { }
		}

		public RA2RadarTerrainShading(Actor self, RA2RadarTerrainShadingInfo info)
		{
			map = self.World.Map;
			this.info = info;
		}

		public static Color ShadeColor(Color color, float brightness = 0.5f)
		{
			if (brightness == 0.5f)
				return Color.FromArgb(color.A, color.R >> 1, color.G >> 1, color.B >> 1);

			return Color.FromArgb(
				color.A,
				((int)(color.R * brightness)).Clamp(0, 255),
				((int)(color.G * brightness)).Clamp(0, 255),
				((int)(color.B * brightness)).Clamp(0, 255));
		}

		bool IRadarTerrainLayer.TryGetTerrainColorPair(MPos uv, out (Color Left, Color Right) value)
		{
			var (left, right) = map.GetTerrainColorPair(uv);
			value = (ShadeColor(left, info.Brightness), ShadeColor(right, info.Brightness));
			return true;
		}
	}
}
