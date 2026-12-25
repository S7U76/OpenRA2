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
using OpenRA.Graphics;
using OpenRA.Mods.Cnc.Activities;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cnc.Traits
{
	sealed class PortableChronoInfo : PausableConditionalTraitInfo, Requires<IMoveInfo>
	{
		[Desc("Cooldown in ticks until the unit can teleport.")]
		public readonly int ChargeDelay = 500;

		[Desc("Red Alert 2 leptons per recovery frame. Zero uses the fixed ChargeDelay.")]
		public readonly int ChronoDistanceFactor = 0;

		[Desc("Minimum recovery time in original Red Alert 2 simulation frames.")]
		public readonly int ChronoMinimumDelay = 0;

		[Desc("Teleport on normal move orders instead of requiring force-move or deploy.")]
		public readonly bool TeleportOnMove = false;

		[GrantedConditionReference]
		[Desc("Condition granted during the teleport cooldown.")]
		public readonly string CooldownCondition = null;

		[Desc("Can the unit teleport only a certain distance?")]
		public readonly bool HasDistanceLimit = true;

		[Desc("The maximum distance in cells this unit can teleport (only used if HasDistanceLimit = true).")]
		public readonly int MaxDistance = 12;

		[Desc("Sound to play when teleporting.")]
		public readonly string ChronoshiftSound = "chrotnk1.aud";

		[Desc("Image used for the teleport effects. Defaults to the actor's type.")]
		public readonly string Image = null;

		[SequenceReference(nameof(Image), allowNullImage: true)]
		[Desc("Sequence played where the unit teleported from.")]
		public readonly string WarpInSequence = null;

		[SequenceReference(nameof(Image), allowNullImage: true)]
		[Desc("Sequence played where the unit teleported to.")]
		public readonly string WarpOutSequence = null;

		[PaletteReference]
		[Desc("Palette used for the teleport effects.")]
		public readonly string Palette = "effect";

		[CursorReference]
		[Desc("Cursor to display when able to deploy the actor.")]
		public readonly string DeployCursor = "deploy";

		[CursorReference]
		[Desc("Cursor to display when unable to deploy the actor.")]
		public readonly string DeployBlockedCursor = "deploy-blocked";

		[CursorReference]
		[Desc("Cursor to display when targeting a teleport location.")]
		public readonly string TargetCursor = "chrono-target";

		[CursorReference]
		[Desc("Cursor to display when the targeted location is blocked.")]
		public readonly string TargetBlockedCursor = "move-blocked";

		[Desc("Kill cargo on teleporting.")]
		public readonly bool KillCargo = true;

		[Desc("Flash the screen on teleporting.")]
		public readonly bool FlashScreen = false;

		[VoiceReference]
		public readonly string Voice = "Action";

		[Desc("Range circle color.")]
		public readonly Color CircleColor = Color.FromArgb(128, Color.LawnGreen);

		[Desc("Range circle line width.")]
		public readonly float CircleWidth = 1;

		[Desc("Range circle border color.")]
		public readonly Color CircleBorderColor = Color.FromArgb(96, Color.Black);

		[Desc("Range circle border width.")]
		public readonly float CircleBorderWidth = 3;

		[Desc("Color to use for the target line.")]
		public readonly Color TargetLineColor = Color.LawnGreen;

		public override object Create(ActorInitializer init) { return new PortableChrono(init.Self, this); }
	}

	sealed class PortableChrono : PausableConditionalTrait<PortableChronoInfo>, IIssueOrder, IResolveOrder, ITick, ISelectionBar, IOrderVoice, IProductionRallyMover, ITeleportMover, ISync
	{
		readonly Actor self;
		readonly IMove move;
		[Sync]
		int chargeTick = 0;
		int chargeDuration;
		int cooldownToken = Actor.InvalidConditionToken;

		public PortableChrono(Actor self, PortableChronoInfo info)
			: base(info)
		{
			this.self = self;
			move = self.Trait<IMove>();
			chargeDuration = info.ChargeDelay;
		}

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled || IsTraitPaused)
				return;

			if (chargeTick > 0 && --chargeTick == 0 && cooldownToken != Actor.InvalidConditionToken)
				cooldownToken = self.RevokeCondition(cooldownToken);
		}

		public IEnumerable<IOrderTargeter> Orders
		{
			get
			{
				if (IsTraitDisabled)
					yield break;

				yield return new PortableChronoOrderTargeter(Info);
				if (!Info.TeleportOnMove)
					yield return new DeployOrderTargeter("PortableChronoDeploy", 5,
						() => CanTeleport ? Info.DeployCursor : Info.DeployBlockedCursor);
			}
		}

		public Order IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued)
		{
			if (order.OrderID == "PortableChronoDeploy")
			{
				// HACK: Switch the global order generator instead of actually issuing an order
				if (CanTeleport)
					self.World.OrderGenerator = new PortableChronoOrderGenerator(self, this);

				// HACK: We need to issue a fake order to stop the game complaining about the bodge above
				return new Order(order.OrderID, self, Target.Invalid, queued);
			}

			if (order.OrderID == "PortableChronoTeleport")
				return new Order(order.OrderID, self, target, queued);

			return null;
		}

		public void ResolveOrder(Actor self, Order order)
		{
			if (IsTraitDisabled)
				return;

			if (order.OrderString == "PortableChronoTeleport" && order.Target.Type != TargetType.Invalid && !self.IsConditionActive("invulnerability"))
			{
				var cell = self.World.Map.CellContaining(order.Target.CenterPosition);
				if (Info.TeleportOnMove && (!self.World.Map.ContainsPlayableCell(cell) || (!self.Owner.IsBot && !self.Owner.Shroud.IsExplored(cell))))
					return;

				var maxDistance = Info.HasDistanceLimit ? Info.MaxDistance : (int?)null;
				if (!order.Queued)
					self.CancelActivity();

				if (Info.TeleportOnMove)
					self.QueueActivity(new WaitFor(() => CanTeleport));

				if (maxDistance != null)
					self.QueueActivity(move.MoveWithinRange(order.Target, WDist.FromCells(maxDistance.Value), targetLineColor: Info.TargetLineColor));

				self.QueueActivity(new Teleport(self, cell, maxDistance, Info.KillCargo, Info.FlashScreen, Info.ChronoshiftSound));
				if (!Info.TeleportOnMove)
					self.QueueActivity(move.MoveTo(cell, 5, targetLineColor: Info.TargetLineColor));
				self.ShowTargetLines();
			}
		}

		public bool SkipsCreationReturnToCell => !IsTraitDisabled && Info.TeleportOnMove;

		public bool UsesTeleportMovement => !IsTraitDisabled && Info.TeleportOnMove;

		public Activity CreateTeleportActivity(Actor self, CPos destination, Color? targetLineColor = null)
		{
			var maxDistance = Info.HasDistanceLimit ? Info.MaxDistance : (int?)null;
			var wait = new WaitFor(() => CanTeleport);
			if (maxDistance != null)
				wait.Queue(move.MoveWithinRange(Target.FromCell(self.World, destination), WDist.FromCells(maxDistance.Value),
					targetLineColor: targetLineColor ?? Info.TargetLineColor));

			wait.Queue(new Teleport(self, destination, maxDistance, Info.KillCargo, Info.FlashScreen, Info.ChronoshiftSound));
			return wait;
		}

		public bool QueueRallyMove(Actor self, List<CPos> exitLocations)
		{
			if (IsTraitDisabled || !Info.TeleportOnMove || exitLocations.Count == 0)
				return false;

			var maxDistance = Info.HasDistanceLimit ? Info.MaxDistance : (int?)null;
			foreach (var cell in exitLocations)
			{
				self.QueueActivity(new WaitFor(() => CanTeleport));
				if (maxDistance != null)
					self.QueueActivity(move.MoveWithinRange(Target.FromCell(self.World, cell), WDist.FromCells(maxDistance.Value), targetLineColor: Info.TargetLineColor));

				self.QueueActivity(new Teleport(self, cell, maxDistance, Info.KillCargo, Info.FlashScreen, Info.ChronoshiftSound));
			}

			return true;
		}

		string IOrderVoice.VoicePhraseForOrder(Actor self, Order order)
		{
			return order.OrderString == "PortableChronoTeleport" ? Info.Voice : null;
		}

		public void OnTeleport(WPos sourcePosition)
		{
			var destinationPosition = self.CenterPosition;
			chargeDuration = Info.ChargeDelay;
			if (Info.ChronoDistanceFactor > 0)
			{
				// classic YR: distance in 256 leptons per cell and 104 per isometric height level.
				var offset = destinationPosition - sourcePosition;
				var leptons = self.World.Map.Grid.Type == MapGridType.RectangularIsometric
					? new WVec((int)(((long)offset.X + offset.Y) * 256 / 1448),
						(int)(((long)offset.Y - offset.X) * 256 / 1448), (int)((long)offset.Z * 104 / 724))
					: offset / 4;
				var distance = leptons.Length;
				var frames = Math.Max(Info.ChronoMinimumDelay, distance / Info.ChronoDistanceFactor);
				chargeDuration = (frames * 5 + 5) / 6;
			}

			chargeTick = chargeDuration;
			if (chargeTick > 0 && cooldownToken == Actor.InvalidConditionToken)
				cooldownToken = self.GrantCondition(Info.CooldownCondition);

			var image = Info.Image ?? self.Info.Name;
			if (Info.WarpInSequence != null)
				self.World.AddFrameEndTask(w => w.Add(new SpriteEffect(sourcePosition, w, image, Info.WarpInSequence, Info.Palette)));

			if (Info.WarpOutSequence != null)
				self.World.AddFrameEndTask(w => w.Add(new SpriteEffect(destinationPosition, w, image, Info.WarpOutSequence, Info.Palette)));
		}

		public bool CanTeleport => !IsTraitDisabled && !IsTraitPaused && chargeTick <= 0 && !self.IsConditionActive("invulnerability");

		float ISelectionBar.GetValue()
		{
			if (IsTraitDisabled || chargeDuration == 0)
				return 0f;

			return (float)(chargeDuration - chargeTick) / chargeDuration;
		}

		Color ISelectionBar.GetColor() { return Color.Magenta; }
		bool ISelectionBar.DisplayWhenEmpty => false;

		protected override void TraitDisabled(Actor self)
		{
			chargeTick = 0;
			if (cooldownToken != Actor.InvalidConditionToken)
				cooldownToken = self.RevokeCondition(cooldownToken);
		}
	}

	sealed class PortableChronoOrderTargeter : IOrderTargeter
	{
		readonly PortableChronoInfo info;

		public PortableChronoOrderTargeter(PortableChronoInfo info)
		{
			this.info = info;
		}

		public string OrderID => "PortableChronoTeleport";
		public int OrderPriority => 5;
		public bool IsQueued { get; private set; }
		public bool TargetOverridesSelection(Actor self, in Target target, List<Actor> actorsAt, CPos xy, TargetModifiers modifiers) { return true; }

		public bool CanTarget(Actor self, in Target target, ref TargetModifiers modifiers, ref string cursor)
		{
			if (modifiers.HasModifier(TargetModifiers.ForceMove)
				|| (info.TeleportOnMove && target.Type == TargetType.Terrain && !modifiers.HasModifier(TargetModifiers.ForceAttack)))
			{
				var xy = self.World.Map.CellContaining(target.CenterPosition);

				IsQueued = modifiers.HasModifier(TargetModifiers.ForceQueue);

				if (self.IsInWorld)
				{
					if (info.TeleportOnMove && (!self.World.Map.ContainsPlayableCell(xy) || !self.Owner.Shroud.IsExplored(xy)))
					{
						cursor = info.TargetBlockedCursor;
						return true;
					}

					if (!self.Owner.Shroud.IsExplored(xy))
						return false;

					cursor = info.TargetCursor;
					return true;
				}

				return false;
			}

			return false;
		}
	}

	sealed class PortableChronoOrderGenerator : OrderGenerator
	{
		readonly Actor self;
		readonly PortableChrono portableChrono;
		readonly PortableChronoInfo info;

		public PortableChronoOrderGenerator(Actor self, PortableChrono portableChrono)
		{
			this.self = self;
			this.portableChrono = portableChrono;
			info = portableChrono.Info;
		}

		protected override IEnumerable<Order> OrderInner(World world, CPos cell, int2 worldPixel, MouseInput mi)
		{
			if (mi.Button == Game.Settings.Game.MouseButtonPreference.Cancel)
			{
				world.CancelInputMode();
				yield break;
			}

			if (self.IsInWorld && self.Location != cell
				&& self.Trait<PortableChrono>().CanTeleport && self.Owner.Shroud.IsExplored(cell))
			{
				world.CancelInputMode();
				yield return new Order("PortableChronoTeleport", self, Target.FromCell(world, cell), mi.Modifiers.HasModifier(Modifiers.Shift));
			}
		}

		protected override void SelectionChanged(World world, IEnumerable<Actor> selected)
		{
			if (!selected.Contains(self))
				world.CancelInputMode();
		}

		protected override void Tick(World world)
		{
			if (portableChrono.IsTraitDisabled || portableChrono.IsTraitPaused)
			{
				world.CancelInputMode();
				return;
			}
		}

		protected override IEnumerable<IRenderable> Render(WorldRenderer wr, World world) { yield break; }

		protected override IEnumerable<IRenderable> RenderAboveShroud(WorldRenderer wr, World world) { yield break; }

		protected override IEnumerable<IRenderable> RenderAnnotations(WorldRenderer wr, World world)
		{
			if (!self.IsInWorld || self.Owner != self.World.LocalPlayer)
				yield break;

			if (!info.HasDistanceLimit)
				yield break;

			yield return new RangeCircleAnnotationRenderable(
				self.CenterPosition,
				WDist.FromCells(info.MaxDistance),
				0,
				info.CircleColor,
				info.CircleWidth,
				info.CircleBorderColor,
				info.CircleBorderWidth);
		}

		protected override string GetCursor(World world, CPos cell, int2 worldPixel, MouseInput mi)
		{
			if (self.IsInWorld && self.Location != cell
				&& portableChrono.CanTeleport && self.Owner.Shroud.IsExplored(cell))
				return info.TargetCursor;
			else
				return info.TargetBlockedCursor;
		}
	}
}
