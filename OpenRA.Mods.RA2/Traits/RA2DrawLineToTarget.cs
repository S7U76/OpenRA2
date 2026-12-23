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

using System.Collections.Generic;
using System.Linq;
using OpenRA.Activities;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Mods.RA2.Orders;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public sealed class RA2OrderEffectsInfo : OrderEffectsInfo
	{
		public override object Create(ActorInitializer init) => new RA2OrderEffects(this);
	}

	public sealed class RA2OrderEffects : OrderEffects
	{
		int targetLinesUntil;

		public RA2OrderEffects(RA2OrderEffectsInfo info) : base(info) { }

		// classic RA2 uses one 25-frame display timer for the entire selection.
		internal void ResetTargetLines(World world) => targetLinesUntil = world.WorldTick + 25;
		internal bool ShowsTargetLines(World world) => world.WorldTick < targetLinesUntil;

		protected override bool OrderIssued(World world, Target target)
		{
			ResetTargetLines(world);
			return base.OrderIssued(world, target);
		}
	}

	[Desc("Displays RA2 movement and attack target lines for selected units.")]
	public class RA2DrawLineToTargetInfo : DrawLineToTargetInfo
	{
		public override object Create(ActorInitializer init) { return new RA2DrawLineToTarget(this); }
	}

	public class RA2DrawLineToTarget : DrawLineToTarget, INotifySelected
	{
		// PALETTE.PAL indices 3 and 8 as RGB565, expanded to RGB888.
		internal static readonly Color MoveColor = Color.FromArgb(0, 170, 0);
		internal static readonly Color AttackColor = Color.FromArgb(173, 0, 0);

		public RA2DrawLineToTarget(RA2DrawLineToTargetInfo info)
			: base(info) { }

		void INotifySelected.Selected(Actor self)
		{
			if (self.Owner == self.World.LocalPlayer)
				self.World.WorldActor?.TraitOrDefault<RA2OrderEffects>()?.ResetTargetLines(self.World);

			ShowTargetLines(self);
		}

		static Activity ActiveActivity(Actor self)
		{
			var activity = self.CurrentActivity;
			while (activity != null && activity.IsCanceling)
				activity = activity.NextActivity;

			return activity;
		}

		static Target AttackTarget(Actor self, Activity activity)
		{
			var target = activity switch
			{
				Attack attack => attack.CurrentTarget,
				FlyAttack attack => attack.CurrentTarget,
				RocketeerAttackActivity attack => attack.CurrentTarget,
				RocketeerRetaliationActivity attack => attack.CurrentAttack?.CurrentTarget ?? Target.Invalid,
				AttackMoveActivity attackMove => attackMove.CurrentAttackTarget,
				_ => Target.Invalid
			};
			if (target.Type != TargetType.Invalid)
				return target;

			foreach (var attack in self.TraitsImplementing<AttackFollow>())
			{
				if (attack.IsTraitDisabled)
					continue;

				if (attack.RequestedTarget.Type != TargetType.Invalid)
					return attack.RequestedTarget;
				if (attack.IsAiming && attack.OpportunityTarget.Type != TargetType.Invalid)
					return attack.OpportunityTarget;
			}

			return Target.Invalid;
		}

		static Target MovementTarget(Actor self, Activity activity)
		{
			if (activity is Move { Destination: { } cell })
				return cell.Layer == 0 ? Target.FromCell(self.World, cell) : Target.FromPos(self.World.GetCustomMovementLayers()[cell.Layer].CenterOfCell(cell));
			if (activity is Fly or RocketeerMove or AttackMoveActivity)
				return activity.TargetLineNodes(self).FirstOrDefault(node => node.Target.Type != TargetType.Invalid && node.Tile == null)?.Target ?? Target.Invalid;

			return Target.Invalid;
		}

		internal static bool TryGetActiveOrderTarget(Actor actor, out WPos targetPos, out bool isAttack)
		{
			targetPos = WPos.Zero;
			isAttack = false;

			var activity = ActiveActivity(actor);
			var attackTarget = AttackTarget(actor, activity);
			if (attackTarget.Type != TargetType.Invalid)
			{
				targetPos = attackTarget.CenterPosition;
				isAttack = true;
				return true;
			}

			var moveTarget = MovementTarget(actor, activity);
			if (moveTarget.Type != TargetType.Invalid)
			{
				targetPos = moveTarget.CenterPosition;
				isAttack = false;
				return true;
			}

			// Catch specialist actions targeting structures/units (e.g. Engineer capture, Tanya C4, Spy infiltration)
			if (activity != null)
			{
				var node = activity.TargetLineNodes(actor).FirstOrDefault(n => n.Target.Type != TargetType.Invalid);
				if (node.Target.Type != TargetType.Invalid)
				{
					targetPos = node.Target.CenterPosition;
					isAttack = node.Color.R > node.Color.G;
					return true;
				}
			}

			return false;
		}

		public static bool ShouldShowOrderLine(TargetLinesType mode, bool timerActive, bool forceModifier)
		{
			return mode switch
			{
				TargetLinesType.Disabled => false,
				TargetLinesType.Automatic => true,
				_ => timerActive || forceModifier
			};
		}

		protected override IEnumerable<IRenderable> RenderAnnotations(Actor self, WorldRenderer wr)
		{
			if (!self.IsInWorld || self.IsDead)
				return Enumerable.Empty<IRenderable>();

			var targetLinesMode = Game.Settings?.Game?.TargetLines ?? TargetLinesType.Manual;
			if (self.Owner == self.World.LocalPlayer)
			{
				if (self.World.OrderGenerator is RA2UnitOrderGenerator planner
					&& planner.TryGetPendingRenderPath(self, out var pendingPoints, out var drawNodes))
					return new[] { new RA2WaypointRenderable(pendingPoints, drawNodes) };

				if (targetLinesMode != TargetLinesType.Disabled)
				{
					List<WPos> route = null;
					for (var a = self.CurrentActivity; a != null; a = a.NextActivity)
					{
						if (!a.IsCanceling && a is RA2Waypoint)
						{
							if (route == null)
								route = new List<WPos> { self.CenterPosition };
							foreach (var node in a.TargetLineNodes(self))
								route.Add(node.Target.CenterPosition);
						}
					}

					if (route != null && route.Count > 1)
						return new[] { new RA2WaypointRenderable(route.ToArray()) };
				}
			}

			if (targetLinesMode == TargetLinesType.Disabled)
				return Enumerable.Empty<IRenderable>();

			var activity = ActiveActivity(self);
			var attack = AttackTarget(self, activity);
			var attacking = attack.Type != TargetType.Invalid;
			if (!attacking && activity is not (Move or Fly or RocketeerMove or AttackMoveActivity or Attack or FlyAttack or RocketeerAttackActivity or RocketeerRetaliationActivity))
				return base.RenderAnnotations(self, wr);

			var world = self.World;
			if (self.Owner != world.LocalPlayer || world.OrderGenerator is RA2UnitOrderGenerator { IsPlanning: true })
				return Enumerable.Empty<IRenderable>();

			var timerActive = world.WorldActor?.TraitOrDefault<RA2OrderEffects>()?.ShowsTargetLines(world) == true;
			var forceModifier = Game.GetModifierKeys().HasModifier(Modifiers.Shift)
				|| (world.OrderGenerator is ForceModifiersOrderGenerator forced && forced.Modifiers != Modifiers.None);
			if (!ShouldShowOrderLine(targetLinesMode, timerActive, forceModifier))
				return Enumerable.Empty<IRenderable>();

			// FootClass prefers the attack target when both destinations are present.
			var target = attacking ? attack : MovementTarget(self, activity);
			return target.Type == TargetType.Invalid ? Enumerable.Empty<IRenderable>() :
				new IRenderable[] { new RA2OrderLineRenderable(self.CenterPosition, target.CenterPosition, attacking ? AttackColor : MoveColor) };
		}
	}
}
