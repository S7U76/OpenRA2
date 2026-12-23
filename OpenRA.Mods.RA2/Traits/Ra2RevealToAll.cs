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
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Campaign;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Ports Red Alert 2 1.006 RevealToAll=yes (BuildingClass::Grand_Opening, " +
		"DisplayClass::All_To_Look, TechnoClass::Limbo: " +
		"reveals the building's Sight circle to non-allied players, emits the yellow radar event 0x0C, " +
		"and plays the EVA Detected notification outside campaign missions.")]
	public class Ra2RevealToAllInfo : ConditionalTraitInfo
	{
		[Desc("Sight radius revealed to non-allied players (matches the building's Sight in RA2 rules.ini).")]
		public readonly WDist Range = WDist.FromCells(4);

		[NotificationReference("Speech")]
		[Desc("EVA speech notification played to other non-observer players outside campaign missions.")]
		public readonly string DetectedSpeechNotification = null;

		[Desc("Emit RA2 RadarEventClass type 0x0C (yellow pulsing radar square) on Grand Opening / capture.")]
		public readonly bool EmitRadarEvent = true;

		public override object Create(ActorInitializer init) { return new Ra2RevealToAll(this); }
	}

	public class Ra2RevealToAll : ConditionalTrait<Ra2RevealToAllInfo>,
		INotifyAddedToWorld, INotifyRemovedFromWorld, INotifyKilled, INotifyActorDisposing, INotifyOwnerChanged, INotifySold
	{
		readonly HashSet<Player> activePlayers = new();
		bool grandOpeningDone;
		bool isSelling;

		public Ra2RevealToAll(Ra2RevealToAllInfo info)
			: base(info) { }

		PPos[] ComputeProjectedCells(Actor self)
		{
			var map = self.World.Map;
			var radiusCells = Math.Max(1, Info.Range.Length / 1024);
			if (radiusCells > AffectsShroud.Ra2MaxSightCells)
				radiusCells = AffectsShroud.Ra2MaxSightCells;

			return Shroud.Ra2ProjectedCellsInRange(map, self.CenterPosition, radiusCells, AffectsShroud.Ra2RevealByHeightMaxDelta);
		}

		void SyncShroudSources(Actor self)
		{
			var cells = ComputeProjectedCells(self);
			foreach (var player in self.World.Players)
			{
				var shouldReveal = player != self.Owner && !self.Owner.IsAlliedWith(player);
				if (shouldReveal)
				{
					if (activePlayers.Add(player))
						player.Shroud.AddSource(this, Shroud.SourceType.Visibility, cells);
				}
				else if (activePlayers.Remove(player))
					player.Shroud.RemoveSource(this);
			}
		}

		void RemoveAllSources()
		{
			foreach (var player in activePlayers)
				player.Shroud.RemoveSource(this);

			activePlayers.Clear();
		}

		void EmitDetectionAlerts(Actor self)
		{
			if (Info.EmitRadarEvent)
			{
				var radarPings = self.World.WorldActor.TraitOrDefault<RadarPings>();
				if (radarPings != null)
				{
					foreach (var player in self.World.Players)
					{
						if (player == self.Owner || player.NonCombatant || player.Spectating)
							continue;

						radarPings.TryAddCombatAlert(player, self.CenterPosition, CombatRadarAlert.SuperweaponDetected);
					}
				}
			}

			// EVA Detected plays only for non-owner, non-observer players outside Campaign (Session.Type != 0).
			if (string.IsNullOrEmpty(Info.DetectedSpeechNotification))
				return;

			if (self.World.WorldActor.TraitOrDefault<RA2CampaignEngine>() != null)
				return;

			var localPlayer = self.World.LocalPlayer;
			if (localPlayer is { Spectating: false, NonCombatant: false } && localPlayer != self.Owner)
				Game.Sound.PlayNotification(self.World.Map.Rules, localPlayer, "Speech", Info.DetectedSpeechNotification, localPlayer.Faction.InternalName);
		}

		void TriggerGrandOpening(Actor self, bool captured)
		{
			if (!self.IsInWorld || isSelling)
				return;

			if (!captured)
			{
				if (grandOpeningDone)
					return;

				grandOpeningDone = true;
			}

			SyncShroudSources(self);
			EmitDetectionAlerts(self);
		}

		void INotifyAddedToWorld.AddedToWorld(Actor self)
		{
			if (!IsTraitDisabled)
				TriggerGrandOpening(self, captured: false);
		}

		protected override void TraitEnabled(Actor self)
		{
			if (self.IsInWorld)
				TriggerGrandOpening(self, captured: false);
		}

		protected override void TraitDisabled(Actor self)
		{
			RemoveAllSources();
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			if (!IsTraitDisabled && self.IsInWorld && !isSelling)
				TriggerGrandOpening(self, captured: true);
		}

		void INotifySold.Selling(Actor self)
		{
			isSelling = true;
			RemoveAllSources();
		}

		void INotifySold.Sold(Actor self) { }

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			RemoveAllSources();
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			RemoveAllSources();
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			RemoveAllSources();
		}
	}
}
