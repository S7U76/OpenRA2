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
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Yuri's Revenge Tech Secret Lab: deterministically unlocks one secret unit/building technology for the capturing player while held.")]
	public class YrTechSecretLabInfo : ConditionalTraitInfo, ITechTreePrerequisiteInfo
	{
		[Desc("Pool of secret actor IDs that this Secret Lab can unlock (YR default: snipe, terror, deso, yuriclone, tnkd, ttnk, dtruck, gtgcan).")]
		public readonly string[] SecretActors =
		{
			"snipe", "terror", "deso", "yuriclone", "tnkd", "ttnk", "dtruck", "gtgcan"
		};

		[Desc("Optional fixed actor ID to unlock instead of rolling from SecretActors.")]
		public readonly string FixedSecretActor = null;

		[Desc("Prefix applied to the unlocked actor ID to form the provided TechTree prerequisite (e.g. 'secretlab.snipe').")]
		public readonly string PrerequisitePrefix = "secretlab.";

		[Desc("Map of actor ID -> faction internal name that natively owns that actor (excluded when rolling for that faction).")]
		public readonly Dictionary<string, string> NativeFactions = new(StringComparer.OrdinalIgnoreCase)
		{
			{ "snipe", "england" },
			{ "terror", "cuba" },
			{ "deso", "iraq" },
			{ "yuriclone", "yuri" },
			{ "tnkd", "germany" },
			{ "ttnk", "russia" },
			{ "dtruck", "libya" },
			{ "gtgcan", "france" }
		};

		IEnumerable<string> ITechTreePrerequisiteInfo.Prerequisites(ActorInfo info)
		{
			if (!string.IsNullOrEmpty(FixedSecretActor))
			{
				yield return PrerequisitePrefix + FixedSecretActor.ToLowerInvariant();
				yield break;
			}

			foreach (var actor in SecretActors)
			{
				if (!string.IsNullOrEmpty(actor))
					yield return PrerequisitePrefix + actor.ToLowerInvariant();
			}
		}

		public override object Create(ActorInitializer init) => new YrTechSecretLab(init.Self, this);
	}

	public class YrTechSecretLab : ConditionalTrait<YrTechSecretLabInfo>, ITechTreePrerequisite, INotifyOwnerChanged, ISync
	{
		readonly List<string> activePrerequisites = new();
		TechTree techTree;

		[Sync]
		int selectedIndex = -1;

		public string UnlockedActor => selectedIndex >= 0 && selectedIndex < Info.SecretActors.Length
			? Info.SecretActors[selectedIndex]
			: (!string.IsNullOrEmpty(Info.FixedSecretActor) ? Info.FixedSecretActor.ToLowerInvariant() : null);

		public YrTechSecretLab(Actor self, YrTechSecretLabInfo info)
			: base(info)
		{
		}

		public IEnumerable<string> ProvidesPrerequisites => !IsTraitDisabled ? activePrerequisites : Array.Empty<string>();

		protected override void Created(Actor self)
		{
			base.Created(self);
			techTree = self.Owner.PlayerActor.TraitOrDefault<TechTree>();
			AssignIfPlayable(self, self.Owner);
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			var oldTechTree = oldOwner?.PlayerActor?.TraitOrDefault<TechTree>();
			techTree = newOwner?.PlayerActor?.TraitOrDefault<TechTree>();
			AssignIfPlayable(self, newOwner);
			oldTechTree?.ActorChanged(self);
			techTree?.ActorChanged(self);
		}

		protected override void TraitEnabled(Actor self)
		{
			AssignIfPlayable(self, self.Owner);
			techTree?.ActorChanged(self);
		}

		protected override void TraitDisabled(Actor self)
		{
			activePrerequisites.Clear();
			techTree?.ActorChanged(self);
		}

		void AssignIfPlayable(Actor self, Player owner)
		{
			activePrerequisites.Clear();

			if (IsTraitDisabled || owner == null || owner.NonCombatant || !owner.Playable)
				return;

			if (!string.IsNullOrEmpty(Info.FixedSecretActor))
			{
				activePrerequisites.Add(Info.PrerequisitePrefix + Info.FixedSecretActor.ToLowerInvariant());
				return;
			}

			if (Info.SecretActors.Length == 0)
				return;

			var faction = owner.Faction?.InternalName ?? string.Empty;
			if (selectedIndex < 0 || selectedIndex >= Info.SecretActors.Length || IsNativeToFaction(Info.SecretActors[selectedIndex], faction))
				selectedIndex = PickSecretIndex(self, faction);

			if (selectedIndex >= 0 && selectedIndex < Info.SecretActors.Length)
				activePrerequisites.Add(Info.PrerequisitePrefix + Info.SecretActors[selectedIndex].ToLowerInvariant());
		}

		bool IsNativeToFaction(string actorId, string faction)
		{
			if (string.IsNullOrEmpty(actorId) || string.IsNullOrEmpty(faction))
				return false;

			return Info.NativeFactions.TryGetValue(actorId, out var nativeFaction)
				&& string.Equals(nativeFaction, faction, StringComparison.OrdinalIgnoreCase);
		}

		int PickSecretIndex(Actor self, string faction)
		{
			var candidates = new List<int>(Info.SecretActors.Length);
			for (var i = 0; i < Info.SecretActors.Length; i++)
			{
				var actorId = Info.SecretActors[i];
				if (string.IsNullOrEmpty(actorId) || IsNativeToFaction(actorId, faction))
					continue;

				if (!self.World.Map.Rules.Actors.ContainsKey(actorId.ToLowerInvariant()))
					continue;

				candidates.Add(i);
			}

			if (candidates.Count == 0)
			{
				for (var i = 0; i < Info.SecretActors.Length; i++)
				{
					if (!string.IsNullOrEmpty(Info.SecretActors[i]))
						candidates.Add(i);
				}
			}

			if (candidates.Count == 0)
				return -1;

			var pick = self.World.SharedRandom.Next(candidates.Count);
			return candidates[pick];
		}
	}
}
