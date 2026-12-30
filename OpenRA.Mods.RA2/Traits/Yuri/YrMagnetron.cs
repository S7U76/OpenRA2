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
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Allows a ground vehicle to be lifted, pulled through the air, and dropped by a Yuri Magnetron.")]
	public class YrMagnetronVictimInfo : ConditionalTraitInfo, Requires<MobileInfo>
	{
		[GrantedConditionReference]
		[Desc("Condition granted while lifted or falling (pauses Mobile movement and weapons).")]
		public readonly string Condition = "magnetron-lifted";

		[Desc("Maximum altitude (WDist) a Magnetron lifts this vehicle to.")]
		public readonly WDist MaxAltitude = new(1536);

		[Desc("Vertical lift speed in WDist per tick.")]
		public readonly int LiftSpeed = 48;

		[Desc("Downward gravity acceleration in WDist per tick^2 while falling.")]
		public readonly int Gravity = 32;

		[Desc("Horizontal distance to the Magnetron at which the lifted vehicle is released/dropped.")]
		public readonly WDist MinDropDistance = WDist.FromCells(2);

		[Desc("Maximum impact damage dealt when dropped onto passable ground from full altitude.")]
		public readonly int MaxDropDamage = 180;

		[Desc("Damage dealt to an underlying building if the vehicle is dropped onto it.")]
		public readonly int BuildingCrushDamage = 200;

		[Desc("Explosion image/sequence spawned on ground/building impact.")]
		public readonly string ImpactImage = "explosion";

		public readonly string GroundImpactSequence = "small_clsn";
		public readonly string BuildingImpactSequence = "medium_clsn";
		public readonly string WaterImpactSequence = "large_watersplash";

		public readonly string[] ImpactSounds = { "gexp14a.wav" };
		public readonly string[] WaterSplashSounds = { "gwat1a.wav" };

		public override object Create(ActorInitializer init) => new YrMagnetronVictim(init.Self, this);
	}

	public class YrMagnetronVictim : ConditionalTrait<YrMagnetronVictimInfo>, ITick, INotifyKilled, INotifyActorDisposing, ISync
	{
		readonly Mobile mobile;

		Actor liftedBy;
		Actor lastMagnetron;

		[Sync]
		int holdTicksRemaining;

		[Sync]
		int currentPullSpeed;

		[Sync]
		int liftAltitude;

		[Sync]
		int peakDropAltitude;

		[Sync]
		bool isFalling;

		[Sync]
		int fallVelocity;

		[Sync]
		WPos airbornePos;

		int conditionToken = Actor.InvalidConditionToken;

		public bool IsLifted => liftedBy != null && !isFalling;
		public bool IsFalling => isFalling;
		public bool IsAirborne => liftedBy != null || isFalling;
		public int LiftAltitude => liftAltitude;
		public Actor LiftedBy => liftedBy;

		public YrMagnetronVictim(Actor self, YrMagnetronVictimInfo info)
			: base(info)
		{
			mobile = self.Trait<Mobile>();
		}

		public bool Grab(Actor self, Actor magnetron, int pullSpeed, int holdDuration)
		{
			if (IsTraitDisabled || self.IsDead || !self.IsInWorld || magnetron == null || magnetron.IsDead)
				return false;

			// If already grabbed by a different alive Magnetron, keep the existing grab until released.
			if (liftedBy != null && liftedBy != magnetron && !liftedBy.IsDead && liftedBy.IsInWorld)
				return false;

			var newlyGrabbed = liftedBy == null && !isFalling;
			liftedBy = magnetron;
			lastMagnetron = magnetron;
			isFalling = false;
			fallVelocity = 0;
			currentPullSpeed = Math.Max(1, pullSpeed);
			holdTicksRemaining = Math.Max(2, holdDuration);

			if (newlyGrabbed)
			{
				airbornePos = self.CenterPosition;
				liftAltitude = Math.Max(0, self.World.Map.DistanceAboveTerrain(airbornePos).Length);
				peakDropAltitude = liftAltitude;
				self.CancelActivity();
				GrantCondition(self);
			}

			return true;
		}

		public void Release(Actor self)
		{
			if (liftedBy == null && !isFalling)
				return;

			liftedBy = null;
			holdTicksRemaining = 0;

			if (liftAltitude > 0)
			{
				isFalling = true;
				peakDropAltitude = Math.Max(peakDropAltitude, liftAltitude);
			}
			else
			{
				isFalling = false;
				RevokeCondition(self);
			}
		}

		void GrantCondition(Actor self)
		{
			if (conditionToken == Actor.InvalidConditionToken && !string.IsNullOrEmpty(Info.Condition))
				conditionToken = self.GrantCondition(Info.Condition);
		}

		void RevokeCondition(Actor self)
		{
			if (conditionToken != Actor.InvalidConditionToken)
				conditionToken = self.RevokeCondition(conditionToken);
		}

		void ITick.Tick(Actor self)
		{
			if (self.IsDead || !self.IsInWorld)
			{
				ClearState(self);
				return;
			}

			if (liftedBy != null && !isFalling)
			{
				if (liftedBy.IsDead || !liftedBy.IsInWorld || --holdTicksRemaining <= 0)
				{
					Release(self);
					return;
				}

				// Rise smoothly toward MaxAltitude.
				var maxAlt = Info.MaxAltitude.Length;
				liftAltitude = Math.Min(maxAlt, liftAltitude + Info.LiftSpeed);
				peakDropAltitude = Math.Max(peakDropAltitude, liftAltitude);

				// Once partially aloft, pull horizontally toward the Magnetron.
				var targetPos = liftedBy.CenterPosition;
				var dx = targetPos.X - airbornePos.X;
				var dy = targetPos.Y - airbornePos.Y;
				var horizDistSq = (long)dx * dx + (long)dy * dy;
				var minDropSq = (long)Info.MinDropDistance.Length * Info.MinDropDistance.Length;

				if (horizDistSq <= minDropSq)
				{
					Release(self);
					return;
				}

				var newX = airbornePos.X;
				var newY = airbornePos.Y;
				if (liftAltitude >= maxAlt / 3 && horizDistSq > 0)
				{
					var dist = (int)Exts.ISqrt(horizDistSq);
					if (dist > 0)
					{
						var step = Math.Min(currentPullSpeed, Math.Max(0, dist - Info.MinDropDistance.Length));
						newX += (int)((long)dx * step / dist);
						newY += (int)((long)dy * step / dist);
					}
				}

				var clamped = ClampToMap(self.World.Map, newX, newY);
				var probePos = new WPos(clamped.X, clamped.Y, 0);
				var groundZ = -self.World.Map.DistanceAboveTerrain(probePos).Length;
				airbornePos = new WPos(clamped.X, clamped.Y, groundZ + liftAltitude);
				mobile.SetCenterPosition(self, airbornePos);
				return;
			}

			if (isFalling)
			{
				fallVelocity += Info.Gravity;
				liftAltitude = Math.Max(0, liftAltitude - fallVelocity);
				var groundZ = airbornePos.Z - self.World.Map.DistanceAboveTerrain(airbornePos).Length;
				airbornePos = new WPos(airbornePos.X, airbornePos.Y, groundZ + liftAltitude);
				mobile.SetCenterPosition(self, airbornePos);

				if (liftAltitude <= 0)
					HandleLandingImpact(self);
			}
		}

		void HandleLandingImpact(Actor self)
		{
			var attacker = lastMagnetron != null && !lastMagnetron.Disposed ? lastMagnetron : self;
			var dropCell = self.World.Map.CellContaining(airbornePos);
			var dropAltitude = peakDropAltitude;

			isFalling = false;
			fallVelocity = 0;
			liftAltitude = 0;
			peakDropAltitude = 0;
			liftedBy = null;
			lastMagnetron = null;
			RevokeCondition(self);

			var map = self.World.Map;
			var inMap = map.Contains(dropCell);
			var terrainType = inMap ? map.GetTerrainInfo(dropCell).Type : null;

			// 1. Check if dropped over water when the vehicle cannot traverse water -> drown instantly.
			if (!inMap || (string.Equals(terrainType, "Water", StringComparison.OrdinalIgnoreCase)
				&& !mobile.CanEnterCell(dropCell, self, BlockedByActor.None)))
			{
				SpawnEffect(self.World, airbornePos, Info.WaterImpactSequence, Info.WaterSplashSounds);
				self.Kill(attacker);
				return;
			}

			// 2. Check if dropped onto a building -> crush building + destroy vehicle.
			var buildingBelow = self.World.ActorMap.GetActorsAt(dropCell)
				.FirstOrDefault(a => a != self && !a.IsDead && a.Info.HasTraitInfo<BuildingInfo>());
			if (buildingBelow != null)
			{
				if (Info.BuildingCrushDamage > 0)
					buildingBelow.InflictDamage(attacker, new Damage(Info.BuildingCrushDamage));

				SpawnEffect(self.World, airbornePos, Info.BuildingImpactSequence, Info.ImpactSounds);
				self.Kill(attacker);
				return;
			}

			// 3. Check if dropped onto impassable terrain (cliffs, rocks, etc.) -> destroy vehicle.
			if (!mobile.CanEnterCell(dropCell, self, BlockedByActor.None))
			{
				SpawnEffect(self.World, airbornePos, Info.BuildingImpactSequence, Info.ImpactSounds);
				self.Kill(attacker);
				return;
			}

			// 4. Passable ground -> snap cleanly to nearest available cell and apply fall damage.
			var landingCell = FindNearestLandingCell(self, dropCell);
			mobile.SetPosition(self, landingCell);

			var refAlt = Math.Max(1, Info.MaxAltitude.Length);
			var fallDamage = (int)((long)Info.MaxDropDamage * Math.Min(dropAltitude, refAlt) / refAlt);
			if (fallDamage > 0)
			{
				SpawnEffect(self.World, self.CenterPosition, Info.GroundImpactSequence, Info.ImpactSounds);
				self.InflictDamage(attacker, new Damage(fallDamage));
			}
		}

		CPos FindNearestLandingCell(Actor self, CPos origin)
		{
			if (mobile.CanEnterCell(origin, self, BlockedByActor.All))
				return origin;

			foreach (var c in self.World.Map.FindTilesInAnnulus(origin, 1, 3))
			{
				if (mobile.CanEnterCell(c, self, BlockedByActor.All))
					return c;
			}

			return origin;
		}

		static (int X, int Y) ClampToMap(Map map, int x, int y)
		{
			var cell = map.CellContaining(new WPos(x, y, 0));
			if (map.Contains(cell))
				return (x, y);

			var clamped = map.CenterOfCell(map.Clamp(cell));
			return (clamped.X, clamped.Y);
		}

		void SpawnEffect(World world, WPos pos, string sequence, string[] sounds)
		{
			if (!string.IsNullOrEmpty(Info.ImpactImage) && !string.IsNullOrEmpty(sequence))
				world.AddFrameEndTask(w => w.Add(new SpriteEffect(pos, w, Info.ImpactImage, sequence, "effect")));

			if (sounds != null && sounds.Length > 0)
				Game.Sound.Play(SoundType.World, sounds, world, pos);
		}

		void ClearState(Actor self)
		{
			liftedBy = null;
			lastMagnetron = null;
			isFalling = false;
			holdTicksRemaining = 0;
			liftAltitude = 0;
			fallVelocity = 0;
			peakDropAltitude = 0;
			RevokeCondition(self);
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e) => ClearState(self);
		void INotifyActorDisposing.Disposing(Actor self) => ClearState(self);

		protected override void TraitDisabled(Actor self)
		{
			if (IsAirborne)
				Release(self);
		}
	}

	[Desc("Yuri's Revenge Magnetron beam controller: lifts and pulls enemy ground vehicles toward the Magnetron and draws the purple magnetic beam.")]
	public class YrMagnetronBeamInfo : PausableConditionalTraitInfo
	{
		[Desc("Armament names that engage the magnetic lift beam (regular & elite).")]
		public readonly HashSet<string> ArmamentNames = new() { "primary" };

		[Desc("Horizontal pull speed in WDist per tick (normal rank).")]
		public readonly int PullSpeed = 48;

		[Desc("Horizontal pull speed in WDist per tick when rank-elite.")]
		public readonly int ElitePullSpeed = 80;

		[Desc("Condition name identifying elite rank for boosted pull speed.")]
		public readonly string EliteCondition = "rank-elite";

		[Desc("Ticks to maintain the magnetic hold between weapon ROF pulses.")]
		public readonly int HoldDuration = 30;

		[Desc("Visual beam origin offset relative to Magnetron center.")]
		public readonly WVec BeamOffset = new(0, 0, 640);

		[Desc("Outer glow color of the magnetic beam.")]
		public readonly Color OuterColor = Color.FromArgb(200, 175, 64, 255);

		[Desc("Inner core color of the magnetic beam.")]
		public readonly Color InnerColor = Color.FromArgb(255, 240, 195, 255);

		public override object Create(ActorInitializer init) => new YrMagnetronBeam(this);
	}

	public class YrMagnetronBeam : PausableConditionalTrait<YrMagnetronBeamInfo>, INotifyAttack, ITick, IRender, INotifyKilled, INotifyActorDisposing
	{
		Actor activeVictim;
		int beamRemainingTicks;

		public Actor ActiveVictim => activeVictim;

		public YrMagnetronBeam(YrMagnetronBeamInfo info)
			: base(info)
		{
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			if (IsTraitDisabled || IsTraitPaused || !Info.ArmamentNames.Contains(a.Info.Name))
				return;

			var targetActor = target.Type == TargetType.Actor ? target.Actor : null;
			if (targetActor == null || targetActor.IsDead || !targetActor.IsInWorld)
				return;

			var victim = targetActor.TraitOrDefault<YrMagnetronVictim>();
			if (victim == null)
				return;

			// If switching to a new target, release the old one immediately.
			if (activeVictim != null && activeVictim != targetActor && !activeVictim.IsDead)
				activeVictim.TraitOrDefault<YrMagnetronVictim>()?.Release(activeVictim);

			var isElite = a.Info.Weapon.EndsWith("E", StringComparison.Ordinal);
			var pullSpeed = isElite ? Info.ElitePullSpeed : Info.PullSpeed;
			if (victim.Grab(targetActor, self, pullSpeed, Info.HoldDuration))
			{
				activeVictim = targetActor;
				beamRemainingTicks = Info.HoldDuration;
			}
		}

		void ITick.Tick(Actor self)
		{
			if (activeVictim == null)
				return;

			if (self.IsDead || !self.IsInWorld || IsTraitDisabled || IsTraitPaused
				|| activeVictim.IsDead || !activeVictim.IsInWorld || --beamRemainingTicks <= 0)
			{
				ReleaseActive();
				return;
			}

			var victim = activeVictim.TraitOrDefault<YrMagnetronVictim>();
			if (victim == null || !victim.IsLifted || victim.LiftedBy != self)
				activeVictim = null;
		}

		void ReleaseActive()
		{
			if (activeVictim != null && !activeVictim.IsDead && !activeVictim.Disposed)
				activeVictim.TraitOrDefault<YrMagnetronVictim>()?.Release(activeVictim);

			activeVictim = null;
			beamRemainingTicks = 0;
		}

		IEnumerable<IRenderable> IRender.Render(Actor self, WorldRenderer wr)
		{
			if (activeVictim == null || activeVictim.IsDead || !activeVictim.IsInWorld || self.IsDead)
				yield break;

			if (wr.World.FogObscures(self.CenterPosition) && wr.World.FogObscures(activeVictim.CenterPosition))
				yield break;

			var from = self.CenterPosition + Info.BeamOffset;
			var to = activeVictim.CenterPosition + new WVec(0, 0, 256);
			var tick = self.World.WorldTick;

			yield return Ra2GlowingBeamRenderable.CreateMagnetronWave(
				from, to, tick, 192, 24, 0.0,
				Info.OuterColor, 3, false, 0, 1, 2048, WDist.Zero);
			yield return Ra2GlowingBeamRenderable.CreateMagnetronWave(
				from, to, tick, 120, 24, Math.PI,
				Info.InnerColor, 2, true, 0, 1, 2049, WDist.Zero);
		}

		IEnumerable<Rectangle> IRender.ScreenBounds(Actor self, WorldRenderer wr)
		{
			yield break;
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e) => ReleaseActive();
		void INotifyActorDisposing.Disposing(Actor self) => ReleaseActive();

		protected override void TraitDisabled(Actor self) => ReleaseActive();
		protected override void TraitPaused(Actor self) => ReleaseActive();
	}
}
