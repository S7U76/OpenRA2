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
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("This actor can be mind controlled by other actors.")]
	public class MindControllableInfo : PausableConditionalTraitInfo
	{
		[Desc("Condition to grant while under mindcontrol.")]
		[GrantedConditionReference]
		public readonly string Condition = null;

		[Desc("The sound played when the mindcontrol is revoked.")]
		public readonly string[] RevokeControlSounds = Array.Empty<string>();

		[Desc("Map player to transfer this actor to if the owner lost the game.")]
		public readonly string FallbackOwner = "Creeps";

		[Desc("Phobos MindControl.Size: capacity slots consumed when mind-controlled.")]
		public readonly int Size = 1;

		public override object Create(ActorInitializer init) { return new MindControllable(this); }
	}

	public class MindControllable : PausableConditionalTrait<MindControllableInfo>, INotifyKilled, INotifyActorDisposing, INotifyOwnerChanged
	{
		readonly MindControllableInfo info;
		Player creatorOwner;
		bool controlChanging;

		int token = Actor.InvalidConditionToken;

		public Actor Master { get; private set; }
		public bool IsPermanent { get; private set; }
		public int Size => Math.Max(1, info.Size);

		public MindControllable(MindControllableInfo info)
			: base(info)
		{
			this.info = info;
		}

		public void LinkMaster(Actor self, Actor master)
		{
			if (IsPermanent)
				return;

			self.CancelActivity();

			if (Master == null && creatorOwner == null)
				creatorOwner = self.Owner;

			controlChanging = true;

			var oldOwner = self.Owner;
			self.ChangeOwner(master.Owner);

			UnlinkMaster(self, Master);
			Master = master;

			if (token == Actor.InvalidConditionToken && !string.IsNullOrEmpty(Info.Condition))
				token = self.GrantCondition(Info.Condition);

			if (master.Owner == creatorOwner)
				UnlinkMaster(self, master);

			self.World.AddFrameEndTask(_ => controlChanging = false);
		}

		public void UnlinkMaster(Actor self, Actor master)
		{
			if (master == null)
				return;

			self.World.AddFrameEndTask(_ =>
			{
				if (master.IsDead || master.Disposed)
					return;

				master.Trait<MindController>().UnlinkSlave(master, self);
			});

			Master = null;

			if (token != Actor.InvalidConditionToken)
				token = self.RevokeCondition(token);
		}

		public void SetPermanentMindControl(Actor self, Player newOwner)
		{
			if (self == null || self.IsDead || newOwner == null)
				return;

			self.CancelActivity();
			if (creatorOwner == null)
				creatorOwner = self.Owner;

			controlChanging = true;
			UnlinkMaster(self, Master);
			IsPermanent = true;
			self.ChangeOwner(newOwner);

			if (token == Actor.InvalidConditionToken && !string.IsNullOrEmpty(Info.Condition))
				token = self.GrantCondition(Info.Condition);

			self.World.AddFrameEndTask(_ => controlChanging = false);
		}

		public void RevokeMindControl(Actor self, bool forceRemovePermanent = false)
		{
			if (IsPermanent && !forceRemovePermanent)
				return;

			if (Master == null && !IsPermanent)
				return;

			self.CancelActivity();

			controlChanging = true;
			IsPermanent = false;

			if (creatorOwner != null)
			{
				if (creatorOwner.WinState == WinState.Lost)
					self.ChangeOwner(self.World.Players.FirstOrDefault(p => p.InternalName == info.FallbackOwner) ?? creatorOwner);
				else
					self.ChangeOwner(creatorOwner);
			}

			UnlinkMaster(self, Master);

			if (token != Actor.InvalidConditionToken)
				token = self.RevokeCondition(token);

			if (info.RevokeControlSounds.Length != 0)
				Game.Sound.Play(SoundType.World, info.RevokeControlSounds.Random(self.World.SharedRandom), self.CenterPosition);

			self.World.AddFrameEndTask(_ => controlChanging = false);
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			UnlinkMaster(self, Master);
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			UnlinkMaster(self, Master);
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			if (!controlChanging)
				UnlinkMaster(self, Master);
		}

		protected override void TraitDisabled(Actor self)
		{
			if (Master != null)
				RevokeMindControl(self);
		}
	}
}
