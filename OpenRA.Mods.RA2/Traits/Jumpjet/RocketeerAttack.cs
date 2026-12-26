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
using OpenRA.Activities;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public class RocketeerAttackInfo : AttackBaseInfo, Requires<RocketeerInfo>
	{
		internal int AttackDelay, MoveDelay, GuardDelay;
		public override void RulesetLoaded(Ruleset rules, ActorInfo actor)
		{
			base.RulesetLoaded(rules, actor);
			var native = RocketeerTargetRules.For(Game.ModData);
			AttackDelay = (int)(RocketeerTargetRules.GetDouble(native.Section("Attack"), "Rate", .016) * 900);
			MoveDelay = (int)(RocketeerTargetRules.GetDouble(native.Section("Move"), "Rate", .016) * 900);
			GuardDelay = (int)(RocketeerTargetRules.GetDouble(native.Section("Guard"), "Rate", .016) * 900);
		}
		public override object Create(ActorInitializer init) { return new RocketeerAttack(init.Self, this); }
	}
	public class RocketeerAttack : AttackBase, IGameSaveTraitData
	{
		[Sync] int mission = -1;
		[Sync] int nextMission;
		readonly RocketeerAttackInfo nativeInfo;
		readonly Rocketeer movement;
		readonly NativeRocketeerFiringCycle firing = new NativeRocketeerFiringCycle(0);
		RocketeerArmament[] firingArmaments = Array.Empty<RocketeerArmament>();
		Target firingTarget;
		int requestFrame = -1;
		bool firingVisible;
		[Sync] public int FiringStateHash => firing.Hash;
		public RocketeerAttack(Actor self, RocketeerAttackInfo info) : base(self, info) { movement = self.Trait<Rocketeer>(); nativeInfo = info; }
		protected override bool CanAttack(Actor self, in Target target)
		{
			return self.TraitOrDefault<RocketeerNativeTargets>()?.Allows(target) != false && base.CanAttack(self, target);
		}
		protected override void Created(Actor self)
		{
			base.Created(self);
			firingArmaments = Armaments.OfType<RocketeerArmament>().ToArray();
		}

		internal void SetFiringTarget(in Target target, bool visible)
		{
			firingTarget = target;
			firingVisible = visible;
			requestFrame = movement.NativeFrame;
		}

		protected override void Tick(Actor self)
		{
			if (movement.IsNativeStep)
			{
				var frame = movement.NativeFrame;
				var hasTarget = requestFrame == frame && !IsTraitDisabled && firingTarget.IsValidFor(self);
				var motion = movement.Motion;
				var state = motion.State;
				var movingNow = state != JumpjetState.Grounded && state != JumpjetState.Hovering;
				if (hasTarget || movingNow || firing.Pending || firing.Action != 0 || firing.Stage != 0)
				{
					var canFire = false;
					if (hasTarget && firingVisible && !IsTraitPaused && movement.CanFire)
						foreach (var armament in firingArmaments)
							if (armament.ReadyForFiringCycle(self, firingTarget)) { canFire = true; break; }
					var shot = firing.Tick(frame, hasTarget, canFire, motion.Moving,
						movingNow, motion.Speed / motion.MaximumSpeed);
					if (firing.StartedThisTick) movement.FaceTarget(firingTarget.CenterPosition);
					if (shot) DoAttack(self, firingTarget);
				}
			}

			if (wasAiming != IsAiming)
				base.Tick(self);
		}

		List<MiniYamlNode> IGameSaveTraitData.IssueTraitData(Actor self)
		{
			return new List<MiniYamlNode>
			{
				new MiniYamlNode("WorldTick", FieldSaver.FormatValue(self.World.WorldTick)),
				new MiniYamlNode("Firing", FieldSaver.FormatValue(firing.Capture())),
				new MiniYamlNode("Mission", FieldSaver.FormatValue(mission)),
				new MiniYamlNode("NextMission", FieldSaver.FormatValue(nextMission))
			};
		}

		void IGameSaveTraitData.ResolveTraitData(Actor self, List<MiniYamlNode> data)
		{
			if (self.World.IsReplay) return;
			var values = data.ToDictionary(n => n.Key, n => n.Value.Value);
			if (FieldLoader.GetValue<int>("WorldTick", values["WorldTick"]) != self.World.WorldTick) return;
			firing.Restore(FieldLoader.GetValue<int[]>("Firing", values["Firing"]));
			mission = FieldLoader.GetValue<int>("Mission", values["Mission"]);
			nextMission = FieldLoader.GetValue<int>("NextMission", values["NextMission"]);
		}
		internal bool PollMission(int frame, Func<int, int> random)
		{
			return Poll(1, nativeInfo.AttackDelay, frame, random);
		}
		internal bool PollMission(int frame, MersenneTwister random)
		{
			return Poll(1, nativeInfo.AttackDelay, frame, random);
		}
		internal void LeaveAttackMission() { mission = -1; }
		internal void OverrideMission(int value) { mission = value; }
		internal bool PollMove(int frame, Func<int, int> random) { return Poll(2, nativeInfo.MoveDelay, frame, random); }
		internal bool PollMove(int frame, MersenneTwister random) { return Poll(2, nativeInfo.MoveDelay, frame, random); }
		internal bool PollGuard(int frame, Func<int, int> random)
		{
			return Poll(5, nativeInfo.GuardDelay, frame, random);
		}
		internal bool PollGuard(int frame, MersenneTwister random)
		{
			return Poll(5, nativeInfo.GuardDelay, frame, random);
		}
		bool Poll(int value, int delay, int frame, Func<int, int> random)
		{
			// Commence resets the timer only on a different mission; Override/Restore keep it.
			if (mission != value) { mission = value; nextMission = frame; }
			if (frame < nextMission) return false;
			nextMission = frame + delay + random(3);
			return true;
		}
		bool Poll(int value, int delay, int frame, MersenneTwister random)
		{
			// Commence resets the timer only on a different mission; Override/Restore keep it.
			if (mission != value) { mission = value; nextMission = frame; }
			if (frame < nextMission) return false;
			nextMission = frame + delay + random.Next(3);
			return true;
		}
		public override Activity GetAttackActivity(Actor self, AttackSource source, in Target newTarget,
			bool allowMove, bool forceAttack, Color? targetLineColor = null)
		{
			if (self.TraitOrDefault<RocketeerNativeTargets>()?.Allows(newTarget) == false) return new OpenRA.Mods.Common.Activities.Wait(0);
			return new RocketeerAttackActivity(self, newTarget, allowMove, forceAttack, targetLineColor,
				source == AttackSource.AutoTarget && self.TraitOrDefault<RocketeerNativeTargets>() != null);
		}
	}

	public static class JumpjetAttackApproach
	{
		static readonly int[] Angles = { 0, 1, -1, 2, -2, 3, -3, 4, -4, 5, -5, 6, -6, 8, -8, 16, -16, 24, -24, 32, -32, 48, -48, 64, -64 };
		public static IEnumerable<JumpjetPosition> Positions(JumpjetPosition from, JumpjetPosition target, int range, int buildingRadius = 0)
		{
			if (range >= 512) range -= 128;
			var radius = Math.Max(0, (int)(range + buildingRadius - 281.6));
			if (radius > 0 && radius < 255) radius = 255;
			var direction = ((((JumpjetLocomotion.Direction(target, from) >> 7) + 1) >> 1) & 255);
			for (; radius > 204.8; radius -= 256)
				foreach (var offset in Angles)
				{
					var angle = ((short)((direction + offset) << 8) - 16383) * -9.587672516830327E-05;
					var x = JumpjetMath.Position(target.X, JumpjetMath.Cos(angle) * radius);
					var y = JumpjetMath.Position(target.Y, -JumpjetMath.Sin(angle) * radius);
					yield return new JumpjetPosition(x / 256 * 256 + 128, y / 256 * 256 + 128, 0);
				}
		}

		internal static bool TryFindSelectablePosition(World world, Actor self, Rocketeer movement, JumpjetPosition from, JumpjetPosition target, int range, int buildingRadius, out JumpjetPosition selected)
		{
			if (range >= 512) range -= 128;
			var radius = Math.Max(0, (int)(range + buildingRadius - 281.6));
			if (radius > 0 && radius < 255) radius = 255;
			var direction = ((((JumpjetLocomotion.Direction(target, from) >> 7) + 1) >> 1) & 255);
			for (; radius > 204.8; radius -= 256)
			{
				for (var i = 0; i < Angles.Length; i++)
				{
					var angle = ((short)((direction + Angles[i]) << 8) - 16383) * -9.587672516830327E-05;
					var x = JumpjetMath.Position(target.X, JumpjetMath.Cos(angle) * radius);
					var y = JumpjetMath.Position(target.Y, -JumpjetMath.Sin(angle) * radius);
					var p = new JumpjetPosition(x / 256 * 256 + 128, y / 256 * 256 + 128, 0);
					if (Rocketeer.CanSelectDestination(world, self, movement.Cell(p)))
					{
						selected = p;
						return true;
					}
				}
			}

			selected = default;
			return false;
		}
	}

	sealed class RocketeerAttackActivity : Activity, IActivityNotifyStanceChanged
	{
		readonly Rocketeer movement;
		readonly RocketeerAttack attack;
		readonly RocketeerNativeTargets nativeTargets;
		readonly bool allowMove, forceAttack;
		readonly Color? color;
		Target target, lastVisible;
		internal bool Passive { get; }
		internal Target CurrentTarget => target;
		readonly bool restoring;
		internal Activity Resume(Actor self) { return new RocketeerAttackActivity(self, target, allowMove, forceAttack, color, Passive, true); }
		public RocketeerAttackActivity(Actor self, in Target target, bool allowMove, bool forceAttack, Color? color, bool passive = false, bool restoring = false)
		{
			Passive = passive; this.restoring = restoring;
			movement = self.Trait<Rocketeer>(); attack = self.Trait<RocketeerAttack>();
			nativeTargets = passive ? self.Trait<RocketeerNativeTargets>() : null;
			this.target = target; this.allowMove = allowMove; this.forceAttack = forceAttack; this.color = color;
			var type = target.Type;
			if (type != TargetType.Invalid && (type != TargetType.Actor || target.Actor.CanBeViewedByPlayer(self.Owner)))
				lastVisible = Target.FromPos(target.CenterPosition);
		}
		protected override void OnFirstRun(Actor self) { if (restoring) attack.OverrideMission(Passive ? 5 : 1); }
		public override bool Tick(Actor self)
		{
			if (!IsCanceling && !attack.IsTraitDisabled && !movement.IsNativeStep) return false;
			attack.IsAiming = false;
			movement.ClearAim();
			if (IsCanceling || attack.IsTraitDisabled) return true;
			// Mission dispatch precedes the Techno targeting timer.
			var guardDue = Passive && attack.PollGuard(movement.NativeFrame, self.World.SharedRandom);
			target = target.Recalculate(self.Owner, out var hidden);
			if (Passive) target = nativeTargets.Poll(target);
			if (!hidden && target.IsValidFor(self)) lastVisible = Target.FromTargetPositions(target);
			var current = hidden || !target.IsValidFor(self) ? lastVisible : target;
			if (!current.IsValidFor(self)) return true;
			var cachedArmaments = attack.CachedArmaments;
			var range = WDist.Zero;
			var anyArmament = false;
			if (cachedArmaments != null)
			{
				if (forceAttack || (target.Type != TargetType.Terrain && target.Type != TargetType.Invalid && !target.RequiresForceFire))
				{
					Player owner = null;
					if (target.Type == TargetType.FrozenActor) owner = target.FrozenActor.Owner;
					else if (target.Type == TargetType.Actor) owner = target.Actor.Owner;
					for (var i = 0; i < cachedArmaments.Length; i++)
					{
						var a = cachedArmaments[i];
						if (!attack.CanArmamentTarget(a, target, forceAttack, owner)) continue;
						anyArmament = true;
						var r = a.MaxRange();
						if (r > range) range = r;
					}
				}
			}
			else
			{
				foreach (var a in attack.ChooseArmamentsForTarget(target, forceAttack))
				{
					anyArmament = true;
					var r = a.MaxRange();
					if (r > range) range = r;
				}
			}
			if (!anyArmament) return true;
			attack.SetFiringTarget(target, !hidden);
			var inRange = RocketeerWeaponRange.Contains(self, current, range);
			movement.Motion.HasTarget = true;
			if (movement.Motion.State == JumpjetState.Grounded && (!Passive || guardDue)) movement.MoveTo(self.CenterPosition);
			if (Passive ? guardDue : attack.PollMission(movement.NativeFrame, self.World.SharedRandom))
			{
				if (!inRange && allowMove)
				{
					var radius = 0;
					if (target.Type == TargetType.Actor && target.Actor.Info.HasTraitInfo<BuildingInfo>())
					{
						var dimensions = target.Actor.Info.TraitInfo<BuildingInfo>().Dimensions;
						radius = (dimensions.X + dimensions.Y) * 64;
					}
					if (JumpjetAttackApproach.TryFindSelectablePosition(self.World, self, movement, movement.Motion.Position,
						movement.NativeCoordinates(Rocketeer.FromWorld(current.CenterPosition)), range.Length / 4, radius, out var selectedPos))
						movement.MoveTo(movement.WorldPosition(selectedPos));
				}
			}
			if (!movement.CanFire) return false;
			if (!inRange) return !Passive && !allowMove;
			if (hidden || !target.IsValidFor(self)) return true;
			attack.IsAiming = true;
			return false;
		}
		protected override void OnLastRun(Actor self)
		{
			attack.IsAiming = false; movement.Motion.HasTarget = false;
			movement.ClearAim();
			if (!IsCanceling && !Passive) attack.LeaveAttackMission();
		}
		void IActivityNotifyStanceChanged.StanceChanged(Actor self, AutoTarget autoTarget, UnitStance oldStance, UnitStance newStance)
		{
			if (!forceAttack && newStance < oldStance) Cancel(self);
		}
		public override IEnumerable<Target> GetTargets(Actor self) { yield return target; }
		public override bool TargetsActor(Actor self, Actor target) { return this.target.Type == TargetType.Actor && this.target.Actor == target; }
		public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self) { if (color.HasValue) yield return new TargetLineNode(target, color.Value); }
	}
}
