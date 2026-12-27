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
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.AresPhobos
{
	[Desc("Ares FactoryPlant trait: discounts production cost and/or build time per queue category while owned and active.")]
	public class AresFactoryPlantInfo : ConditionalTraitInfo
	{
		[Desc("Global cost multiplier percentage (default 100 = unchanged, 75 = 25% discount).")]
		public readonly int CostMultiplier = 100;

		[Desc("Global build-time multiplier percentage (default 100).")]
		public readonly int BuildTimeMultiplier = 100;

		public readonly int InfantryCostMultiplier = 100;
		public readonly int UnitsCostMultiplier = 100;
		public readonly int BuildingsCostMultiplier = 100;
		public readonly int AircraftCostMultiplier = 100;

		public readonly int InfantryTimeMultiplier = 100;
		public readonly int UnitsTimeMultiplier = 100;
		public readonly int BuildingsTimeMultiplier = 100;
		public readonly int AircraftTimeMultiplier = 100;

		public override object Create(ActorInitializer init) => new AresFactoryPlant(init.Self, this);
	}

	public class AresFactoryPlant : ConditionalTrait<AresFactoryPlantInfo>, IActorProductionCostModifier, IActorProductionTimeModifier
	{
		readonly Actor self;

		public AresFactoryPlant(Actor self, AresFactoryPlantInfo info)
			: base(info)
		{
			this.self = self;
		}

		bool IsOperational => !IsTraitDisabled
			&& !(self?.TraitOrDefault<AresEmpDisable>()?.IsEmpDisabled ?? false);

		public int GetCostModifierForQueue(string queue)
		{
			if (!IsOperational)
				return 100;

			var cat = (queue ?? "").Trim().ToLowerInvariant() switch
			{
				"infantry" => Info.InfantryCostMultiplier,
				"vehicle" or "ship" => Info.UnitsCostMultiplier,
				"building" or "support" => Info.BuildingsCostMultiplier,
				"aircraft" => Info.AircraftCostMultiplier,
				_ => 100
			};

			return Math.Clamp((int)Math.Round(Info.CostMultiplier * (cat / 100.0)), 1, 1000);
		}

		public int GetTimeModifierForQueue(string queue)
		{
			if (!IsOperational)
				return 100;

			var cat = (queue ?? "").Trim().ToLowerInvariant() switch
			{
				"infantry" => Info.InfantryTimeMultiplier,
				"vehicle" or "ship" => Info.UnitsTimeMultiplier,
				"building" or "support" => Info.BuildingsTimeMultiplier,
				"aircraft" => Info.AircraftTimeMultiplier,
				_ => 100
			};

			return Math.Clamp((int)Math.Round(Info.BuildTimeMultiplier * (cat / 100.0)), 1, 1000);
		}

		int IActorProductionCostModifier.GetActorProductionCostModifier(ActorInfo unit, string queue) => GetCostModifierForQueue(queue);
		int IActorProductionTimeModifier.GetActorProductionTimeModifier(ActorInfo unit, string queue) => GetTimeModifierForQueue(queue);
	}

	[Desc("Ares RadarJamRadius trait: jams enemy radar structures within Radius.")]
	public class AresRadarJammerInfo : ConditionalTraitInfo
	{
		[Desc("Radar jam radius (RadarJamRadius).")]
		public readonly WDist Radius = WDist.FromCells(10);

		public override object Create(ActorInitializer init) => new AresRadarJammer(init.Self, this);
	}

	public class AresRadarJammer : ConditionalTrait<AresRadarJammerInfo>
	{
		readonly Actor self;

		public AresRadarJammer(Actor self, AresRadarJammerInfo info)
			: base(info)
		{
			this.self = self;
		}

		public bool IsJammingActive => !IsTraitDisabled
			&& self.IsInWorld && !self.IsDead
			&& Info.Radius.Length > 0
			&& !(self.TraitOrDefault<AresEmpDisable>()?.IsEmpDisabled ?? false);

		public static bool IsRadarJammedAt(World world, Player targetPlayer, WPos pos)
		{
			if (world == null || targetPlayer == null)
				return false;

			foreach (var pair in world.ActorsWithTrait<AresRadarJammer>())
			{
				if (!pair.Trait.IsJammingActive)
					continue;

				if (pair.Actor.Owner.RelationshipWith(targetPlayer) != PlayerRelationship.Enemy)
					continue;

				if ((pair.Actor.CenterPosition - pos).HorizontalLengthSquared <= pair.Trait.Info.Radius.LengthSquared)
					return true;
			}

			return false;
		}
	}

	[Desc("Ares InhibitorRange trait: inhibits enemy superweapons and tactical abilities targeting within Range.")]
	public class AresInhibitorInfo : ConditionalTraitInfo
	{
		[Desc("Inhibition radius (InhibitorRange).")]
		public readonly WDist Range = WDist.FromCells(12);

		public override object Create(ActorInitializer init) => new AresInhibitor(init.Self, this);
	}

	public class AresInhibitor : ConditionalTrait<AresInhibitorInfo>, ISupportPowerInhibitor
	{
		readonly Actor self;

		public AresInhibitor(Actor self, AresInhibitorInfo info)
			: base(info)
		{
			this.self = self;
		}

		public bool IsInhibiting => !IsTraitDisabled
			&& self.IsInWorld && !self.IsDead
			&& Info.Range.Length > 0
			&& !(self.TraitOrDefault<AresEmpDisable>()?.IsEmpDisabled ?? false);

		bool ISupportPowerInhibitor.IsTargetInhibited(Player activator, WPos targetPos)
		{
			if (!IsInhibiting || activator == null)
				return false;

			if (self.Owner.RelationshipWith(activator) != PlayerRelationship.Enemy)
				return false;

			return (self.CenterPosition - targetPos).HorizontalLengthSquared <= Info.Range.LengthSquared;
		}

		public static bool IsInhibitedFor(World world, Player activator, WPos targetPos)
		{
			if (world == null || activator == null)
				return false;

			foreach (var pair in world.ActorsWithTrait<AresInhibitor>())
			{
				if (!pair.Trait.IsInhibiting)
					continue;

				if (pair.Actor.Owner.RelationshipWith(activator) != PlayerRelationship.Enemy)
					continue;

				if ((pair.Actor.CenterPosition - targetPos).HorizontalLengthSquared <= pair.Trait.Info.Range.LengthSquared)
					return true;
			}

			return false;
		}
	}

	[Desc("Phobos DigitalDisplay trait: renders numeric HP / Shield / Ammo readouts above units and buildings.")]
	public class PhobosDigitalDisplayInfo : ConditionalTraitInfo
	{
		public readonly bool ShowHealth = true;
		public readonly bool ShowShield = true;
		public readonly bool ShowAmmo = true;
		public readonly bool VisibleWhenSelectedOnly = true;
		public readonly string Font = "TinyBold";

		public override object Create(ActorInitializer init) => new PhobosDigitalDisplay(init.Self, this);
	}

	public class PhobosDigitalDisplay : ConditionalTrait<PhobosDigitalDisplayInfo>, IRenderAnnotations
	{
		readonly Actor self;

		public PhobosDigitalDisplay(Actor self, PhobosDigitalDisplayInfo info)
			: base(info)
		{
			this.self = self;
		}

		public string BuildDisplayText()
		{
			var parts = new List<string>(3);
			if (Info.ShowHealth)
			{
				var h = self.TraitOrDefault<IHealth>();
				if (h != null)
					parts.Add($"HP:{h.HP}/{h.MaxHP}");
			}

			if (Info.ShowShield)
			{
				var sh = self.TraitOrDefault<PhobosShield>();
				if (sh != null && !sh.IsTraitDisabled)
					parts.Add($"SH:{sh.CurrentStrength}/{sh.MaxStrength}");
			}

			if (Info.ShowAmmo)
			{
				var ammo = self.TraitOrDefault<AmmoPool>();
				if (ammo != null && ammo.Info.Ammo > 0)
					parts.Add($"AM:{ammo.CurrentAmmoCount}/{ammo.Info.Ammo}");
			}

			return string.Join(" ", parts);
		}

		bool IRenderAnnotations.SpatiallyPartitionable => true;

		IEnumerable<IRenderable> IRenderAnnotations.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			if (IsTraitDisabled || !self.IsInWorld || self.IsDead || self.World.FogObscures(self))
				yield break;

			if (Info.VisibleWhenSelectedOnly && !self.World.Selection.Contains(self))
				yield break;

			var text = BuildDisplayText();
			if (string.IsNullOrEmpty(text))
				yield break;

			yield return new DigitalDisplayRenderable(self, text, Info.Font);
		}

		sealed class DigitalDisplayRenderable : IRenderable, IFinalizedRenderable
		{
			readonly Actor actor;
			readonly string text;
			readonly string fontName;

			public DigitalDisplayRenderable(Actor actor, string text, string fontName)
			{
				this.actor = actor;
				this.text = text;
				this.fontName = fontName;
			}

			public WPos Pos => actor.CenterPosition;
			public int ZOffset => 15;
			public bool IsDecoration => true;
			public IRenderable WithZOffset(int offset) => this;
			public IRenderable OffsetBy(in WVec offset) => this;
			public IRenderable AsDecoration() => this;
			public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;
			public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;
			public void RenderDebugGeometry(WorldRenderer wr) { }

			public void Render(WorldRenderer wr)
			{
				if (!actor.IsInWorld || actor.IsDead)
					return;

				if (!Game.Renderer.Fonts.TryGetValue(fontName, out var font) && !Game.Renderer.Fonts.TryGetValue("Tiny", out font))
					return;

				var pos = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(actor.CenterPosition));
				var sz = font.Measure(text);
				var drawPos = new float2(pos.X - sz.X / 2f, pos.Y - 38);
				font.DrawTextWithContrast(text, drawPos, Color.FromArgb(220, 255, 220), Color.Black, 1);
			}
		}
	}

	[Desc("Phobos LaserTrail trait: draws smooth fading colored laser ribbons behind moving units and aircraft.")]
	public class PhobosLaserTrailInfo : ConditionalTraitInfo
	{
		public readonly Color Color = Color.FromArgb(80, 220, 255);
		public readonly bool UseHouseColor = false;
		public readonly int FadeDuration = 20;
		public readonly int Thickness = 2;
		public readonly int MinimumSegmentLength = 128;

		public override object Create(ActorInitializer init) => new PhobosLaserTrail(init.Self, this);
	}

	public class PhobosLaserTrail : ConditionalTrait<PhobosLaserTrailInfo>, ITick, IRenderAnnotations
	{
		readonly Actor self;
		readonly List<(WPos Start, WPos End, int Age)> segments = new();
		WPos? lastPos;

		public int ActiveSegmentCount => segments.Count;

		public PhobosLaserTrail(Actor self, PhobosLaserTrailInfo info)
			: base(info)
		{
			this.self = self;
		}

		void ITick.Tick(Actor self)
		{
			for (var i = segments.Count - 1; i >= 0; i--)
			{
				var seg = segments[i];
				var nextAge = seg.Age + 1;
				if (nextAge >= Math.Max(1, Info.FadeDuration))
					segments.RemoveAt(i);
				else
					segments[i] = (seg.Start, seg.End, nextAge);
			}

			if (IsTraitDisabled || !self.IsInWorld || self.IsDead)
			{
				lastPos = null;
				return;
			}

			var cur = self.CenterPosition;
			if (lastPos.HasValue)
			{
				var delta = cur - lastPos.Value;
				if (delta.LengthSquared >= Info.MinimumSegmentLength * Info.MinimumSegmentLength)
				{
					segments.Add((lastPos.Value, cur, 0));
					lastPos = cur;
				}
			}
			else
			{
				lastPos = cur;
			}
		}

		bool IRenderAnnotations.SpatiallyPartitionable => false;

		IEnumerable<IRenderable> IRenderAnnotations.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			if (segments.Count == 0 || !self.IsInWorld)
				yield break;

			var baseColor = Info.UseHouseColor && self.Owner != null ? self.Owner.Color : Info.Color;
			yield return new LaserTrailRenderable(self.CenterPosition, segments.ToArray(), baseColor, Math.Max(1, Info.FadeDuration), Math.Max(1, Info.Thickness));
		}

		sealed class LaserTrailRenderable : IRenderable, IFinalizedRenderable
		{
			readonly WPos anchor;
			readonly (WPos Start, WPos End, int Age)[] segments;
			readonly Color baseColor;
			readonly int fadeDuration;
			readonly float thickness;

			public LaserTrailRenderable(WPos anchor, (WPos Start, WPos End, int Age)[] segments, Color baseColor, int fadeDuration, float thickness)
			{
				this.anchor = anchor;
				this.segments = segments;
				this.baseColor = baseColor;
				this.fadeDuration = fadeDuration;
				this.thickness = thickness;
			}

			public WPos Pos => anchor;
			public int ZOffset => 5;
			public bool IsDecoration => true;
			public IRenderable WithZOffset(int offset) => this;
			public IRenderable OffsetBy(in WVec offset) => this;
			public IRenderable AsDecoration() => this;
			public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;
			public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;
			public void RenderDebugGeometry(WorldRenderer wr) { }

			public void Render(WorldRenderer wr)
			{
				var cr = Game.Renderer.RgbaColorRenderer;
				foreach (var (s, e, age) in segments)
				{
					var alpha = (int)Math.Clamp((1f - (float)age / fadeDuration) * 255f, 0f, 255f);
					if (alpha <= 0)
						continue;

					var p1 = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(s));
					var p2 = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(e));
					cr.DrawLine(p1, p2, thickness, Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));
				}
			}
		}
	}
}
