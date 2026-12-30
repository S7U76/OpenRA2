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
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.AresPhobos
{
	[Desc("Ares DetonateOnAllMapObjects=yes warhead: triggers a payload weapon on every matching actor across the map.")]
	public class AresDetonateAllWarhead : Warhead
	{
		[WeaponReference]
		[Desc("Payload weapon detonated on each matching actor.")]
		public readonly string PayloadWeapon = null;

		[Desc("Direct fallback damage when PayloadWeapon is unset.")]
		public readonly int Damage = 0;

		[Desc("Optional whitelist of actor IDs (DetonateOnAllMapObjects.AffectTypes). Empty = all.")]
		public readonly HashSet<string> AffectTypes = new(StringComparer.OrdinalIgnoreCase);

		[Desc("Optional blacklist of actor IDs (DetonateOnAllMapObjects.IgnoreTypes).")]
		public readonly HashSet<string> IgnoreTypes = new(StringComparer.OrdinalIgnoreCase);

		[ThreadStatic]
		static bool isDetonating;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (isDetonating)
				return;

			var firedBy = args.SourceActor;
			if (firedBy == null || firedBy.World == null)
				return;

			var world = firedBy.World;
			WeaponInfo payload = null;
			if (!string.IsNullOrEmpty(PayloadWeapon))
				world.Map.Rules.Weapons.TryGetValue(PayloadWeapon.ToLowerInvariant(), out payload);

			if (payload == null && Damage == 0)
				return;

			var actors = world.Actors.Where(a =>
				a.IsInWorld && !a.IsDead
				&& IsValidAgainst(a, firedBy)
				&& (AffectTypes.Count == 0 || AffectTypes.Contains(a.Info.Name))
				&& !IgnoreTypes.Contains(a.Info.Name)).ToList();

			if (actors.Count == 0)
				return;

			world.AddFrameEndTask(w =>
			{
				isDetonating = true;
				try
				{
					foreach (var victim in actors)
					{
						if (victim.IsDead || !victim.IsInWorld)
							continue;

						if (payload != null)
							payload.Impact(Target.FromActor(victim), firedBy);
						else if (Damage != 0)
							victim.InflictDamage(firedBy, new Damage(Damage));
					}
				}
				finally
				{
					isDetonating = false;
				}
			});
		}
	}

	[Desc("Ares MindControl.Permanent=yes warhead: permanently transfers susceptible enemy/neutral actors to the firer.")]
	public class AresPermanentMindControlWarhead : Warhead
	{
		public readonly WDist Range = new(512);
		public readonly bool RequireMindControllable = true;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null || firedBy.World == null)
				return;

			var pos = target.CenterPosition;
			var victims = Range.Length > 0
				? firedBy.World.FindActorsOnCircle(pos, Range)
				: (target.Type == TargetType.Actor && target.Actor != null ? new[] { target.Actor } : Array.Empty<Actor>());

			foreach (var victim in victims)
			{
				if (victim == null || victim.IsDead || !victim.IsInWorld || victim == firedBy)
					continue;

				if (!IsValidAgainst(victim, firedBy))
					continue;

				if (victim.GetEnabledTargetTypes().Contains("ImmuneToPsionics"))
					continue;

				var mc = victim.TraitOrDefault<MindControllable>();
				if (mc != null)
				{
					if (mc.IsTraitDisabled || mc.IsTraitPaused)
						continue;

					mc.SetPermanentMindControl(victim, firedBy.Owner);
				}
				else if (!RequireMindControllable)
				{
					victim.CancelActivity();
					victim.ChangeOwner(firedBy.Owner);
				}
			}
		}
	}

	[Desc("Ares Trench / Urban Combat (Trench.Kind, UC.PassThrough, UC.FatalRate, UC.DamageMultiplier) trait for garrisonable buildings and trenches.")]
	public class AresTrenchInfo : ConditionalTraitInfo
	{
		[Desc("Logical trench family name (Trench.Kind). Non-empty enables garrison transfer between adjacent matching trenches.")]
		public readonly string TrenchKind = null;

		[Desc("Percentage chance (0..100) that incoming damage passes through to an occupant (UC.PassThrough).")]
		public readonly int PassThrough = 0;

		[Desc("Percentage chance (0..100) that a pass-through hit kills an occupant instantly (UC.FatalRate).")]
		public readonly int FatalRate = 0;

		[Desc("Damage percentage multiplier applied to pass-through damage (UC.DamageMultiplier).")]
		public readonly int DamageMultiplier = 100;

		[Desc("Maximum cell distance for transferring garrisoned infantry to another friendly trench of the same TrenchKind.")]
		public readonly WDist TraverseRange = WDist.FromCells(3);

		[CursorReference]
		public readonly string TraverseCursor = "enter";

		public override object Create(ActorInitializer init) => new AresTrench(init.Self, this);
	}

	public class AresTrench : ConditionalTrait<AresTrenchInfo>, INotifyDamage, IIssueOrder, IResolveOrder
	{
		public const string TraverseOrderName = "AresTrenchTransfer";

		readonly Actor self;

		public AresTrench(Actor self, AresTrenchInfo info)
			: base(info)
		{
			this.self = self;
		}

		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			if (IsTraitDisabled || e.Damage.Value <= 0)
				return;

			var cargo = self.TraitOrDefault<Cargo>();
			if (cargo == null || cargo.PassengerCount == 0)
				return;

			var passChance = Math.Clamp(Info.PassThrough, 0, 100);
			if (passChance <= 0)
				return;

			if (passChance < 100 && self.World.SharedRandom.Next(100) >= passChance)
				return;

			var passengers = cargo.Passengers.Where(p => !p.IsDead && !p.Disposed).ToList();
			if (passengers.Count == 0)
				return;

			var victim = passengers[self.World.SharedRandom.Next(passengers.Count)];
			var fatalChance = Math.Clamp(Info.FatalRate, 0, 100);
			if (fatalChance > 0 && (fatalChance >= 100 || self.World.SharedRandom.Next(100) < fatalChance))
			{
				victim.Kill(e.Attacker);
				return;
			}

			var dmg = Math.Max(1, e.Damage.Value * Math.Clamp(Info.DamageMultiplier, 0, 1000) / 100);
			victim.InflictDamage(e.Attacker, new Damage(dmg, e.Damage.DamageTypes));
		}

		public bool CanTraverseTo(Actor target)
		{
			if (IsTraitDisabled || string.IsNullOrWhiteSpace(Info.TrenchKind) || target == null || target == self || target.IsDead || !target.IsInWorld)
				return false;

			if (!self.Owner.IsAlliedWith(target.Owner))
				return false;

			var targetTrench = target.TraitOrDefault<AresTrench>();
			if (targetTrench == null || targetTrench.IsTraitDisabled)
				return false;

			if (!Info.TrenchKind.Equals(targetTrench.Info.TrenchKind, StringComparison.OrdinalIgnoreCase))
				return false;

			if ((target.CenterPosition - self.CenterPosition).HorizontalLengthSquared > Info.TraverseRange.LengthSquared)
				return false;

			var srcCargo = self.TraitOrDefault<Cargo>();
			var dstCargo = target.TraitOrDefault<Cargo>();
			if (srcCargo == null || dstCargo == null || srcCargo.PassengerCount == 0)
				return false;

			var nextPax = srcCargo.Passengers.FirstOrDefault();
			var paxWeight = nextPax?.TraitOrDefault<Passenger>()?.Info.Weight ?? 1;
			return dstCargo.HasSpace(paxWeight);
		}

		public int TransferPassengersTo(Actor target)
		{
			if (!CanTraverseTo(target))
				return 0;

			var srcCargo = self.TraitOrDefault<Cargo>();
			var dstCargo = target.TraitOrDefault<Cargo>();
			var moved = 0;

			while (srcCargo.PassengerCount > 0)
			{
				var candidate = srcCargo.Passengers.FirstOrDefault();
				if (candidate == null)
					break;

				var weight = candidate.TraitOrDefault<Passenger>()?.Info.Weight ?? 1;
				if (!dstCargo.HasSpace(weight))
					break;

				var unloaded = srcCargo.Unload(self, candidate);
				if (unloaded == null)
					break;

				dstCargo.Load(target, unloaded);
				moved++;
			}

			return moved;
		}

		IEnumerable<IOrderTargeter> IIssueOrder.Orders
		{
			get
			{
				if (!IsTraitDisabled && !string.IsNullOrWhiteSpace(Info.TrenchKind))
					yield return new TrenchTransferOrderTargeter(this, Info.TraverseCursor);
			}
		}

		Order IIssueOrder.IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued)
		{
			if (order.OrderID == TraverseOrderName)
				return new Order(order.OrderID, self, target, queued);

			return null;
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString == TraverseOrderName && order.Target.Type == TargetType.Actor)
				TransferPassengersTo(order.Target.Actor);
		}

		sealed class TrenchTransferOrderTargeter : UnitOrderTargeter
		{
			readonly AresTrench trench;
			readonly string cursor;

			public TrenchTransferOrderTargeter(AresTrench trench, string cursor)
				: base(TraverseOrderName, 6, cursor, false, true)
			{
				this.trench = trench;
				this.cursor = cursor;
			}

			public override bool CanTargetActor(Actor self, Actor target, TargetModifiers modifiers, ref string c)
			{
				if (!trench.CanTraverseTo(target))
					return false;

				c = cursor;
				return true;
			}

			public override bool CanTargetFrozenActor(Actor self, FrozenActor target, TargetModifiers modifiers, ref string c) => false;
		}
	}

	[Desc("Ares/RA2 FreeUnit trait: spawns a free unit at the nearest passable adjacent cell when this building is placed.")]
	public class AresFreeUnitInfo : TraitInfo
	{
		[FieldLoader.Require]
		[Desc("Actor ID to spawn when this building enters the world.")]
		public readonly string Actor = null;

		[Desc("Optional initial facing of the spawned actor.")]
		public readonly WAngle Facing = WAngle.FromFacing(128);

		public override object Create(ActorInitializer init) => new AresFreeUnit(this);
	}

	public class AresFreeUnit : INotifyAddedToWorld
	{
		readonly AresFreeUnitInfo info;
		bool spawned;

		public AresFreeUnit(AresFreeUnitInfo info)
		{
			this.info = info;
		}

		void INotifyAddedToWorld.AddedToWorld(Actor self)
		{
			if (spawned || string.IsNullOrWhiteSpace(info.Actor))
				return;

			spawned = true;
			var actorId = info.Actor.Trim().ToLowerInvariant();
			if (!self.World.Map.Rules.Actors.TryGetValue(actorId, out var unitInfo))
				return;

			self.World.AddFrameEndTask(w =>
			{
				if (self.IsDead || !self.IsInWorld)
					return;

				var cell = FindSpawnCell(w, self, unitInfo);
				w.CreateActor(actorId, new TypeDictionary
				{
					new OwnerInit(self.Owner),
					new LocationInit(cell),
					new FacingInit(info.Facing)
				});
			});
		}

		static CPos FindSpawnCell(World world, Actor building, ActorInfo unitInfo)
		{
			var posInfo = unitInfo.TraitInfoOrDefault<IPositionableInfo>();
			var center = world.Map.CellContaining(building.CenterPosition);
			foreach (var cell in world.Map.FindTilesInAnnulus(center, 1, 6, true))
			{
				if (!world.Map.Contains(cell))
					continue;

				if (posInfo == null || posInfo.CanEnterCell(world, null, cell))
					return cell;
			}

			return building.Location;
		}
	}

	[TraitLocation(SystemActors.World)]
	[Desc("Ares custom RadType world layer supporting custom radiation colors, decay intervals, warheads, and building damage.")]
	public class AresRadiationTypeLayerInfo : TraitInfo
	{
		[Desc("Unique RadType name matching Radiation.Type / RadType in INI.")]
		public readonly string Name = "radiation";

		[Desc("RGB tint color of contaminated cells (RadSiteColor).")]
		public readonly Color Color = Color.FromArgb(0, 255, 0);

		[Desc("Maximum effective radiation level per cell (RadLevelMax).")]
		public readonly int MaxLevel = 500;

		[Desc("Ticks between radiation decay steps (RadLevelDelay).")]
		public readonly int DecayDelay = 90;

		[Desc("Damage multiplier per radiation level in percent (RadLevelFactor * 100).")]
		public readonly int LevelFactorPercent = 20;

		[Desc("Ticks between damage ticks on mobile units (RadApplicationDelay).")]
		public readonly int ApplicationDelay = 16;

		[Desc("Ticks between damage ticks on buildings (RadApplicationDelay.Building). 0 = buildings immune.")]
		public readonly int BuildingApplicationDelay = 0;

		[WeaponReference]
		[Desc("Optional custom weapon/warhead triggered on contaminated units (RadSiteWarhead).")]
		public readonly string SiteWeapon = null;

		[Desc("Whether radiation damage credits the original firer (RadHasOwner / RadHasInvoker).")]
		public readonly bool HasOwner = false;

		public override object Create(ActorInitializer init) => new AresRadiationTypeLayer(init.Self.World, this);
	}

	public class AresRadiationTypeLayer : ITick, IRenderAnnotations, ISync
	{
		sealed class RadCell
		{
			public int Level;
			public int DecayTicks;
			public Actor SourceActor;
		}

		static readonly BitSet<TargetableType> ImmuneTargetTypes = new("ImmuneToRadiation");

		readonly World world;
		public readonly AresRadiationTypeLayerInfo Info;
		readonly Dictionary<CPos, RadCell> cells = new();
		readonly List<CPos> removeScratch = new();

		[Sync]
		public int ActiveCellCount => cells.Count;

		public AresRadiationTypeLayer(World world, AresRadiationTypeLayerInfo info)
		{
			this.world = world;
			Info = info;
		}

		public int GetLevel(CPos cell) => cells.TryGetValue(cell, out var rc) ? Math.Min(rc.Level, Info.MaxLevel) : 0;

		public void AddRadiation(WPos position, int cellSpread, int level, Actor sourceActor = null)
		{
			if (level <= 0)
				return;

			var center = world.Map.CellContaining(position);
			var spread = Math.Clamp(cellSpread, 0, 16);
			var maxDist = Math.Max(1, spread * 1024 + 512);

			foreach (var cell in world.Map.FindTilesInCircle(center, spread))
			{
				if (!world.Map.Contains(cell))
					continue;

				var dist = (world.Map.CenterOfCell(cell) - position).HorizontalLength;
				var factor = spread == 0 ? 1.0 : Math.Clamp(1.0 - (double)dist / maxDist, 0.1, 1.0);
				var add = Math.Max(1, (int)Math.Round(level * factor));

				if (!cells.TryGetValue(cell, out var rc))
				{
					rc = new RadCell { DecayTicks = Math.Max(1, Info.DecayDelay) };
					cells[cell] = rc;
				}

				rc.Level = Math.Min(Info.MaxLevel * 2, rc.Level + add);
				rc.DecayTicks = Math.Max(1, Info.DecayDelay);
				if (sourceActor != null)
					rc.SourceActor = sourceActor;
			}
		}

		void ITick.Tick(Actor self)
		{
			if (cells.Count == 0)
				return;

			removeScratch.Clear();
			foreach (var kv in cells)
			{
				if (--kv.Value.DecayTicks <= 0)
				{
					kv.Value.DecayTicks = Math.Max(1, Info.DecayDelay);
					var step = Math.Max(1, kv.Value.Level / 5);
					kv.Value.Level -= step;
					if (kv.Value.Level <= 0)
						removeScratch.Add(kv.Key);
				}
			}

			for (var i = 0; i < removeScratch.Count; i++)
				cells.Remove(removeScratch[i]);

			if (cells.Count == 0)
				return;

			var unitTick = Info.ApplicationDelay > 0 && world.WorldTick % Info.ApplicationDelay == 0;
			var buildingTick = Info.BuildingApplicationDelay > 0 && world.WorldTick % Info.BuildingApplicationDelay == 0;
			if (!unitTick && !buildingTick)
				return;

			WeaponInfo siteWeapon = null;
			if (!string.IsNullOrEmpty(Info.SiteWeapon))
				world.Map.Rules.Weapons.TryGetValue(Info.SiteWeapon.ToLowerInvariant(), out siteWeapon);

			foreach (var actor in world.Actors.ToArray())
			{
				if (!actor.IsInWorld || actor.IsDead || actor.Disposed)
					continue;

				if (actor.GetEnabledTargetTypes().Overlaps(ImmuneTargetTypes))
					continue;

				var isBuilding = actor.Info.HasTraitInfo<BuildingInfo>();
				if (isBuilding && !buildingTick)
					continue;
				if (!isBuilding && (!unitTick || !actor.Info.HasTraitInfo<MobileInfo>()))
					continue;

				if (!cells.TryGetValue(actor.Location, out var rc) || rc.Level <= 0)
					continue;

				var effectiveLevel = Math.Min(rc.Level, Info.MaxLevel);
				var attacker = Info.HasOwner && rc.SourceActor != null && !rc.SourceActor.Disposed
					? rc.SourceActor
					: world.WorldActor;

				if (siteWeapon != null)
				{
					siteWeapon.Impact(Target.FromActor(actor), attacker);
				}
				else
				{
					var dmg = Math.Max(1, effectiveLevel * Math.Max(1, Info.LevelFactorPercent) / 100);
					actor.InflictDamage(attacker, new Damage(dmg));
				}
			}
		}

		bool IRenderAnnotations.SpatiallyPartitionable => false;

		IEnumerable<IRenderable> IRenderAnnotations.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			if (cells.Count == 0)
				yield break;

			foreach (var kv in cells)
			{
				if (world.FogObscures(kv.Key))
					continue;

				var frac = Math.Clamp((float)kv.Value.Level / Math.Max(1, Info.MaxLevel), 0.1f, 1f);
				var alpha = (int)Math.Clamp(frac * 96f, 12f, 110f);
				var color = Color.FromArgb(alpha, Info.Color.R, Info.Color.G, Info.Color.B);
				yield return new RadCellQuadRenderable(world.Map.CenterOfCell(kv.Key), color);
			}
		}

		sealed class RadCellQuadRenderable : IRenderable, IFinalizedRenderable
		{
			readonly WPos center;
			readonly Color color;

			public RadCellQuadRenderable(WPos center, Color color)
			{
				this.center = center;
				this.color = color;
			}

			public WPos Pos => center;
			public int ZOffset => -1024;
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
				var top = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(center + new WVec(0, -512, 0)));
				var right = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(center + new WVec(512, 0, 0)));
				var bottom = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(center + new WVec(0, 512, 0)));
				var left = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(center + new WVec(-512, 0, 0)));
				cr.FillTriangle(top, right, bottom, color);
				cr.FillTriangle(top, bottom, left, color);
			}
		}
	}

	[Desc("Ares custom RadType warhead: contaminates cells on the named AresRadiationTypeLayer.")]
	public class AresCreateRadiationWarhead : Warhead
	{
		[Desc("Target AresRadiationTypeLayer name (RadType / Radiation.Type).")]
		public readonly string RadType = "radiation";

		[Desc("Radiation level applied at impact center (RadLevel).")]
		public readonly int RadLevel = 250;

		[Desc("Radiation cell spread radius (CellSpread).")]
		public readonly int CellSpread = 3;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (target.Type == TargetType.Invalid || RadLevel <= 0 || args.SourceActor == null)
				return;

			var world = args.SourceActor.World;
			var layer = world.WorldActor.TraitsImplementing<AresRadiationTypeLayer>()
				.FirstOrDefault(l => l.Info.Name.Equals(RadType, StringComparison.OrdinalIgnoreCase));
			layer?.AddRadiation(target.CenterPosition, CellSpread, RadLevel, args.SourceActor);
		}
	}

	[Desc("Ares AlphaImage visual trait: renders a translucent glow/halo sprite centered on the actor.")]
	public class AresAlphaImageInfo : ConditionalTraitInfo
	{
		[Desc("Sequence image name compiled from AlphaImage= in art*.ini.")]
		public readonly string Image = null;

		[Desc("Sequence name (default 'idle').")]
		public readonly string Sequence = "idle";

		[PaletteReference]
		public readonly string Palette = "effect";

		[Desc("Opacity alpha (0.0 .. 1.0).")]
		public readonly float Alpha = 0.45f;

		public override object Create(ActorInitializer init) => new AresAlphaImage(init.Self, this);
	}

	public class AresAlphaImage : ConditionalTrait<AresAlphaImageInfo>, IRender, ITick
	{
		Animation anim;

		public AresAlphaImage(Actor self, AresAlphaImageInfo info)
			: base(info)
		{
			if (!string.IsNullOrEmpty(info.Image)
				&& self.World.Map.Sequences.Images.Contains(info.Image)
				&& self.World.Map.Sequences.HasSequence(info.Image, info.Sequence))
			{
				anim = new Animation(self.World, info.Image);
				anim.PlayRepeating(info.Sequence);
			}
		}

		void ITick.Tick(Actor self)
		{
			if (!IsTraitDisabled)
				anim?.Tick();
		}

		IEnumerable<IRenderable> IRender.Render(Actor self, WorldRenderer wr)
		{
			if (IsTraitDisabled || anim == null || !self.IsInWorld || self.IsDead)
				yield break;

			if (self.TraitOrDefault<AresEmpDisable>()?.IsEmpDisabled == true)
				yield break;

			var pal = wr.Palette(Info.Palette);
			foreach (var r in anim.Render(self.CenterPosition, WVec.Zero, 1024, pal))
			{
				if (r is SpriteRenderable sr)
					yield return sr.WithAlpha(Math.Clamp(Info.Alpha, 0.05f, 1f));
				else
					yield return r;
			}
		}

		IEnumerable<Rectangle> IRender.ScreenBounds(Actor self, WorldRenderer wr) => Array.Empty<Rectangle>();
	}

	public enum AresSpotlightMode
	{
		None = 0,
		Sweep = 1,
		Circle = 2,
		Follow = 3,
		GroundGlow = 4
	}

	[Desc("Ares Spotlight visual trait: renders a sweeping or directional searchlight cone and terrain glow.")]
	public class AresSpotlightInfo : ConditionalTraitInfo
	{
		public readonly AresSpotlightMode Mode = AresSpotlightMode.Sweep;
		public readonly WDist Distance = WDist.FromCells(6);
		public readonly WDist Radius = WDist.FromCells(2);
		public readonly Color Color = Color.FromArgb(72, 255, 255, 210);
		public readonly int SweepSpeed = 3;

		public override object Create(ActorInitializer init) => new AresSpotlight(init.Self, this);
	}

	public class AresSpotlight : ConditionalTrait<AresSpotlightInfo>, ITick, IRenderAnnotations, INotifyAddedToWorld, INotifyRemovedFromWorld
	{
		readonly Actor self;
		TerrainLighting lighting;
		int lightToken = -1;
		int sweepTick;

		public AresSpotlight(Actor self, AresSpotlightInfo info)
			: base(info)
		{
			this.self = self;
		}

		public bool IsActive => !IsTraitDisabled
			&& Info.Mode != AresSpotlightMode.None
			&& self.IsInWorld && !self.IsDead
			&& !(self.TraitOrDefault<AresEmpDisable>()?.IsEmpDisabled ?? false);

		void INotifyAddedToWorld.AddedToWorld(Actor self)
		{
			lighting = self.World.WorldActor.TraitOrDefault<TerrainLighting>();
			UpdateLight(self);
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			if (lighting != null && lightToken >= 0)
			{
				lighting.RemoveLightSource(lightToken);
				lightToken = -1;
			}
		}

		void UpdateLight(Actor self)
		{
			if (lighting == null)
				return;

			if (!IsActive)
			{
				if (lightToken >= 0)
				{
					lighting.RemoveLightSource(lightToken);
					lightToken = -1;
				}

				return;
			}

			if (lightToken < 0 && Info.Mode is AresSpotlightMode.Circle or AresSpotlightMode.GroundGlow)
			{
				var tint = new float3(Info.Color.R / 255f * 0.35f, Info.Color.G / 255f * 0.35f, Info.Color.B / 255f * 0.35f);
				lightToken = lighting.AddLightSource(self.CenterPosition, Info.Radius, 0.2f, tint);
			}
		}

		void ITick.Tick(Actor self)
		{
			if (IsActive)
				sweepTick += Math.Max(1, Info.SweepSpeed);

			UpdateLight(self);
		}

		bool IRenderAnnotations.SpatiallyPartitionable => true;

		IEnumerable<IRenderable> IRenderAnnotations.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			if (!IsActive || self.World.FogObscures(self))
				yield break;

			var baseAngle = self.TraitOrDefault<Turreted>()?.WorldOrientation.Yaw
				?? self.TraitOrDefault<IFacing>()?.Facing
				?? WAngle.FromFacing(128);

			var angle = Info.Mode switch
			{
				AresSpotlightMode.Sweep => new WAngle((baseAngle.Angle + (int)(Math.Sin(sweepTick * 0.04) * 192)) & 1023),
				AresSpotlightMode.Follow => baseAngle,
				_ => baseAngle
			};

			yield return new SpotlightRenderable(self.CenterPosition, angle, Info.Mode, Info.Distance, Info.Radius, Info.Color);
		}

		sealed class SpotlightRenderable : IRenderable, IFinalizedRenderable
		{
			readonly WPos origin;
			readonly WAngle angle;
			readonly AresSpotlightMode mode;
			readonly WDist distance;
			readonly WDist radius;
			readonly Color color;

			public SpotlightRenderable(WPos origin, WAngle angle, AresSpotlightMode mode, WDist distance, WDist radius, Color color)
			{
				this.origin = origin;
				this.angle = angle;
				this.mode = mode;
				this.distance = distance;
				this.radius = radius;
				this.color = color;
			}

			public WPos Pos => origin;
			public int ZOffset => 10;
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
				var p0 = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(origin + new WVec(0, 0, 512)));
				if (mode is AresSpotlightMode.Circle or AresSpotlightMode.GroundGlow)
				{
					var rLen = Math.Max(512, radius.Length);
					var prev = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(origin + new WVec(rLen, 0, 0)));
					for (var i = 1; i <= 12; i++)
					{
						var rad = i * MathF.PI * 2f / 12f;
						var next = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(origin + new WVec((int)(MathF.Cos(rad) * rLen), (int)(MathF.Sin(rad) * rLen), 0)));
						cr.FillTriangle(p0, prev, next, color);
						prev = next;
					}

					return;
				}

				var forward = new WVec(0, -distance.Length, 0).Rotate(WRot.FromYaw(angle));
				var side = new WVec(Math.Max(512, radius.Length), 0, 0).Rotate(WRot.FromYaw(angle));
				var p1 = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(origin + forward - side));
				var p2 = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(origin + forward + side));
				cr.FillTriangle(p0, p1, p2, color);
			}
		}
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("Ares Prerequisite.List / Prerequisite.List1..N multi-OR prerequisite evaluator attached to Player.")]
	public class AresAlternativePrerequisitesInfo : TraitInfo, ITechTreePrerequisiteInfo
	{
		[Desc("Prerequisite name granted when ANY branch is satisfied.")]
		public readonly string Prerequisite = null;

		[Desc("Semicolon-separated prerequisite branches (comma-separated AND terms per branch).")]
		public readonly string[] Branches = Array.Empty<string>();

		IEnumerable<string> ITechTreePrerequisiteInfo.Prerequisites(ActorInfo info)
		{
			if (!string.IsNullOrEmpty(Prerequisite))
				yield return Prerequisite;
		}

		public override object Create(ActorInitializer init) => new AresAlternativePrerequisites(init.Self, this);
	}

	public class AresAlternativePrerequisites : ITechTreePrerequisite, ITick
	{
		readonly Actor self;
		readonly AresAlternativePrerequisitesInfo info;
		readonly string[][] parsedBranches;
		TechTree techTree;
		int lastTechTreeVersion = -1;
		bool satisfied;

		public IEnumerable<string> ProvidesPrerequisites
		{
			get
			{
				if (satisfied && !string.IsNullOrEmpty(info.Prerequisite))
					yield return info.Prerequisite;
			}
		}

		public AresAlternativePrerequisites(Actor self, AresAlternativePrerequisitesInfo info)
		{
			this.self = self;
			this.info = info;
			var joined = string.Join(",", info.Branches ?? Array.Empty<string>());
			var rawBranches = joined.Contains(';')
				? joined.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				: (info.Branches ?? Array.Empty<string>());
			parsedBranches = rawBranches
				.Select(b => (b ?? "").Split(new[] { ',', '+' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				.Where(arr => arr.Length > 0)
				.ToArray();
		}

		void ITick.Tick(Actor self)
		{
			if (parsedBranches.Length == 0 || string.IsNullOrEmpty(info.Prerequisite))
				return;

			techTree ??= self.TraitOrDefault<TechTree>();
			if (techTree == null)
				return;

			var version = techTree.Version;
			if (version == lastTechTreeVersion)
				return;

			lastTechTreeVersion = version;

			var nowSatisfied = false;
			for (var i = 0; i < parsedBranches.Length; i++)
			{
				if (techTree.HasPrerequisites(parsedBranches[i]))
				{
					nowSatisfied = true;
					break;
				}
			}

			if (nowSatisfied != satisfied)
			{
				satisfied = nowSatisfied;
				techTree.ActorChanged(self);
				lastTechTreeVersion = techTree.Version;
			}
		}
	}

	[Desc("Visual underground dirt ripple indicator for Ares Subterranean / Tunnel Locomotor units while submerged.")]
	public class AresSubterraneanRippleInfo : ConditionalTraitInfo
	{
		public readonly Color RippleColor = Color.FromArgb(165, 130, 96, 62);
		public override object Create(ActorInitializer init) => new AresSubterraneanRipple(this);
	}

	public class AresSubterraneanRipple : ConditionalTrait<AresSubterraneanRippleInfo>, IRenderAnnotations
	{
		public AresSubterraneanRipple(AresSubterraneanRippleInfo info)
			: base(info)
		{
		}

		bool IRenderAnnotations.SpatiallyPartitionable => true;

		IEnumerable<IRenderable> IRenderAnnotations.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			if (IsTraitDisabled || !self.IsInWorld || self.IsDead || self.World.FogObscures(self))
				yield break;

			yield return new SubterraneanRippleRenderable(self, Info.RippleColor);
		}

		sealed class SubterraneanRippleRenderable : IRenderable, IFinalizedRenderable
		{
			readonly Actor actor;
			readonly Color color;

			public SubterraneanRippleRenderable(Actor actor, Color color)
			{
				this.actor = actor;
				this.color = color;
			}

			public WPos Pos => actor.CenterPosition;
			public int ZOffset => 8;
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

				var surfaceZ = actor.CenterPosition.Z - actor.World.Map.DistanceAboveTerrain(actor.CenterPosition).Length;
				var surfacePos = new WPos(actor.CenterPosition.X, actor.CenterPosition.Y, surfaceZ);
				var center = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(surfacePos));
				var pulse = 6f + ((actor.World.WorldTick + (int)actor.ActorID * 3) % 10);
				var cr = Game.Renderer.RgbaColorRenderer;
				var top = new float2(center.X, center.Y - pulse * 0.5f);
				var right = new float2(center.X + pulse, center.Y);
				var bottom = new float2(center.X, center.Y + pulse * 0.5f);
				var left = new float2(center.X - pulse, center.Y);
				cr.DrawLine(top, right, 2f, color);
				cr.DrawLine(right, bottom, 2f, color);
				cr.DrawLine(bottom, left, 2f, color);
				cr.DrawLine(left, top, 2f, color);
			}
		}
	}
}
