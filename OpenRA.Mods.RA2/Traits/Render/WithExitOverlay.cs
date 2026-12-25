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
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Renders an animation when when the actor is leaving from a production building.")]
	public class WithExitOverlayInfo : PausableConditionalTraitInfo, Requires<RenderSpritesInfo>, Requires<BodyOrientationInfo>, Requires<WithSpriteBodyInfo>
	{
		[Desc("Sequence name to use")]
		[SequenceReference]
		public readonly string Sequence = "exit-overlay";

		[Desc("Replace this sprite body while the exit is active instead of drawing an additional overlay.")]
		public readonly string Body = null;

		[Desc("Position relative to body")]
		public readonly WVec Offset = WVec.Zero;

		[Desc("Custom palette name")]
		[PaletteReference("IsPlayerPalette")]
		public readonly string Palette = null;

		[Desc("Custom palette is a player palette BaseName")]
		public readonly bool IsPlayerPalette = false;

		public override object Create(ActorInitializer init) { return new WithExitOverlay(init.Self, this); }
	}

	public class WithExitOverlay : PausableConditionalTrait<WithExitOverlayInfo>, INotifyDamageStateChanged, INotifyProduction, ITick
	{
		sealed class ExitingActorState
		{
			public readonly CPos Exit;
			public bool ReachedExit;
			public int Ticks;

			public ExitingActorState(CPos exit)
			{
				Exit = exit;
			}
		}

		readonly Animation overlay;
		readonly WithSpriteBody body;
		readonly Dictionary<Actor, ExitingActorState> exitingActors = new();
		bool enable;
		CPos exit;

		public WithExitOverlay(Actor self, WithExitOverlayInfo info)
			: base(info)
		{
			var rs = self.Trait<RenderSprites>();
			var body = self.Trait<BodyOrientation>();

			var exitTrait = self.Info.TraitInfos<ExitInfo>().FirstOrDefault();
			if (exitTrait != null)
				exit = self.Location + exitTrait.ExitCell;

			if (info.Body != null)
			{
				this.body = self.TraitsImplementing<WithSpriteBody>().Single(b => b.Info.Name == info.Body);
				return;
			}

			overlay = new Animation(self.World, rs.GetImage(self), () => IsTraitPaused);
			overlay.PlayRepeating(info.Sequence);

			var anim = new AnimationWithOffset(overlay,
				() => body.LocalToWorld(info.Offset.Rotate(body.QuantizeOrientation(self.Orientation))),
				() => IsTraitDisabled || !enable);

			rs.Add(anim, info.Palette, info.IsPlayerPalette);
		}

		void INotifyDamageStateChanged.DamageStateChanged(Actor self, AttackInfo e)
		{
			if (overlay != null)
				overlay.ReplaceAnim(RenderSprites.NormalizeSequence(overlay, e.DamageState, overlay.CurrentSequence.Name));
		}

		void INotifyProduction.UnitProduced(Actor self, Actor other, CPos exit)
		{
			this.exit = exit;
			if (IsTraitDisabled || other == null || other.IsDead || other.Info.HasTraitInfo<AircraftInfo>())
				return;

			if (other.OccupiesSpace is Mobile)
				exitingActors[other] = new ExitingActorState(exit);

			SetEnabled(self, exitingActors.Count > 0);
		}

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled)
				return;

			if (exitingActors.Count > 0)
			{
				var toRemove = new List<Actor>();

				foreach (var kvp in exitingActors)
				{
					var actor = kvp.Key;
					var state = kvp.Value;

					if (actor.IsDead || !actor.IsInWorld || ++state.Ticks > 1500)
					{
						toRemove.Add(actor);
						continue;
					}

					var exitPos = self.World.Map.CenterOfCell(state.Exit);
					var dSq = (actor.CenterPosition - exitPos).HorizontalLengthSquared;

					if (!state.ReachedExit)
					{
						if (dSq <= 1536L * 1536L || actor.Location == state.Exit)
							state.ReachedExit = true;
					}
					else
					{
						if (dSq > 2048L * 2048L && actor.Location != state.Exit)
							toRemove.Add(actor);
					}
				}

				foreach (var a in toRemove)
					exitingActors.Remove(a);
			}

			var rampOccupied = self.World.ActorMap.GetActorsAt(exit).Any(a => a != self && !a.Info.HasTraitInfo<AircraftInfo>());
			SetEnabled(self, exitingActors.Count > 0 || rampOccupied);
		}

		void SetEnabled(Actor self, bool enabled)
		{
			if (enable == enabled)
				return;

			enable = enabled;
			if (body == null)
				return;

			if (enable)
				body.PlayCustomAnimationRepeating(self, Info.Sequence);
			else
				body.CancelCustomAnimation(self);
		}

		protected override void TraitDisabled(Actor self)
		{
			exitingActors.Clear();
			SetEnabled(self, false);
		}
	}
}
