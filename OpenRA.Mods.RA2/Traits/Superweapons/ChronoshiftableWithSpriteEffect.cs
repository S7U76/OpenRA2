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

using OpenRA.Mods.Cnc.Traits;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Can be teleported via Chronoshift power.")]
	public class ChronoshiftableWithSpriteEffectInfo : ChronoshiftableInfo
	{
		[Desc("Image used for the teleport effects. Defaults to the actor's type.")]
		public readonly string Image = null;

		[Desc("Sequence used for the effect played where the unit jumped from.")]
		[SequenceReference("Image", allowNullImage: true)]
		public readonly string WarpInSequence = null;

		[Desc("Sequence used for the effect played where the unit jumped to.")]
		[SequenceReference("Image", allowNullImage: true)]
		public readonly string WarpOutSequence = null;

		[Desc("Palette to render the warp in/out sprites in.")]
		[PaletteReference]
		public readonly string Palette = "effect";

		[Desc("Image used for the Chrono Sphere warp bubble effects.")]
		public readonly string BubbleImage = null;

		[Desc("Sequence for the Chrono Sphere warp out bubble (source).")]
		[SequenceReference(nameof(BubbleImage), allowNullImage: true)]
		public readonly string BubbleSourceSequence = null;

		[Desc("Sequence for the Chrono Sphere warp in bubble (destination).")]
		[SequenceReference(nameof(BubbleImage), allowNullImage: true)]
		public readonly string BubbleTargetSequence = null;

		[Desc("Palette for the Chrono Sphere bubble.")]
		[PaletteReference]
		public readonly string BubblePalette = "effect";

		[Desc("Ticks to keep the unit partially transparent after teleportation. Stock ChronoDelay is 60 original frames.")]
		public readonly int RevealDelay = 60;

		[Desc("Allow Chronosphere to drop this ground vehicle into water, killing it.")]
		public readonly bool Drowns = false;

		[Desc("Matches RA2 TechnoTypeClass Naval=yes (ships and amphibious transports).")]
		public readonly bool IsNaval = false;

		public override object Create(ActorInitializer init) { return new ChronoshiftableWithSpriteEffect(init, this); }
	}

	public class ChronoshiftableWithSpriteEffect : Chronoshiftable, INotifyKilled, INotifyActorDisposing
	{
		// 4 cells squared (4096 * 4096)
		const long MaxClusterDistanceSq = 4096L * 4096L;

		// Deduplicate area bubbles so a group of units chronoshifted together in the same 3x3 footprint
		// only spawns one source bubble and one destination bubble (if configured here).
		static int lastSourceTick = -1;
		static WPos lastSourcePos;
		static int lastTargetTick = -1;
		static WPos lastTargetPos;

		readonly ChronoshiftableWithSpriteEffectInfo info;
		[Sync]
		int phaseTicks;
		int recoveryToken = Actor.InvalidConditionToken;
		[Sync]
		bool teleporting;
		public override bool IsPhasing => teleporting || phaseTicks > 0;
		protected override bool NeedsActiveTick => base.NeedsActiveTick || phaseTicks > 0;
		protected override bool IsNavalUnit => info.IsNaval;
		protected override bool DrownsInWater => info.Drowns;

		public ChronoshiftableWithSpriteEffect(ActorInitializer init, ChronoshiftableWithSpriteEffectInfo info)
			: base(init, info)
		{
			this.info = info;
		}

		protected override void Tick(Actor self)
		{
			base.Tick(self);

			if (phaseTicks > 0 && --phaseTicks == 0)
				ClearPhase(self);
		}

		protected override void TeleportStarted(Actor self)
		{
			if (IsTraitDisabled)
				return;

			teleporting = true;
			phaseTicks = 0;
			if (recoveryToken == Actor.InvalidConditionToken)
				recoveryToken = self.GrantCondition("chronodisable");
			PlayEffects(self, info.WarpInSequence, info.BubbleSourceSequence, ref lastSourceTick, ref lastSourcePos);
		}

		protected override bool IsLethalDestination(Actor self, CPos target)
		{
			var map = self.World.Map;
			return info.Drowns && target.Layer == 0 && map.Contains(target) && map.GetTerrainInfo(target).Type == "Water";
		}

		protected override void TeleportCompleted(Actor self, bool succeeded)
		{
			if (!teleporting)
				return;

			teleporting = false;
			if (!succeeded || IsTraitDisabled)
			{
				ClearPhase(self);
				return;
			}

			// ChronoLockRemaining starts at the actual arrival and uses the stock ChronoDelay.
			phaseTicks = info.RevealDelay;
			PlayEffects(self, info.WarpOutSequence, info.BubbleTargetSequence, ref lastTargetTick, ref lastTargetPos);
			if (phaseTicks <= 0)
				ClearPhase(self);
			else
				self.World.AddActiveTick(self, this);
		}

		void PlayEffects(Actor self, string sequence, string bubbleSequence, ref int lastTick, ref WPos lastPosition)
		{
			var position = self.CenterPosition;
			var image = info.Image ?? self.Info.Name;
			if (sequence != null)
				self.World.AddFrameEndTask(w => w.Add(new SpriteEffect(position, w, image, sequence, info.Palette)));

			if (string.IsNullOrEmpty(info.BubbleImage) || bubbleSequence == null ||
				(self.World.WorldTick == lastTick && (position - lastPosition).HorizontalLengthSquared <= MaxClusterDistanceSq))
				return;

			lastTick = self.World.WorldTick;
			lastPosition = position;
			self.World.AddFrameEndTask(w => w.Add(new SpriteEffect(position, w, info.BubbleImage, bubbleSequence, info.BubblePalette)));
		}

		void ClearPhase(Actor self)
		{
			teleporting = false;
			phaseTicks = 0;
			if (recoveryToken != Actor.InvalidConditionToken)
				recoveryToken = self.RevokeCondition(recoveryToken);
		}

		protected override void TraitDisabled(Actor self) => ClearPhase(self);
		void INotifyKilled.Killed(Actor self, AttackInfo e) => ClearPhase(self);
		void INotifyActorDisposing.Disposing(Actor self) => ClearPhase(self);
	}
}
