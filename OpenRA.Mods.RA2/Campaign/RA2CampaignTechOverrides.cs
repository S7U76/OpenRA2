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

namespace OpenRA.Mods.RA2.Campaign
{
	[TraitLocation(SystemActors.Player)]
	[Desc("Applies dynamic campaign Action 106 (SetObjectTechLevel) prerequisite unlocks for the player tech tree.")]
	public sealed class RA2CampaignTechOverridesInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new RA2CampaignTechOverrides();
	}

	public sealed class RA2CampaignTechOverrides : ITechTreePrerequisite, ISync
	{
		static readonly HashSet<string> FactoryPrerequisites = new(StringComparer.OrdinalIgnoreCase)
		{
			"gacnst", "nacnst", "yacnst",
			"gapile", "nahand", "yabrck", "barracks",
			"gaweap", "naweap", "yaweap",
			"gaairc", "gayard", "nayard", "yayard",
			"garefn", "narefn", "yarefn", "refinery"
		};

		readonly List<string> grantedPrerequisites = new();
		readonly HashSet<string> grantedSet = new(StringComparer.OrdinalIgnoreCase);

		[Sync]
		int syncHash;

		public IEnumerable<string> ProvidesPrerequisites => grantedPrerequisites;

		public static IEnumerable<string> ExtractUnlockPrerequisites(IEnumerable<string> rawPrerequisites)
		{
			if (rawPrerequisites == null)
				yield break;

			foreach (var raw in rawPrerequisites)
			{
				if (string.IsNullOrWhiteSpace(raw))
					continue;

				var cleaned = raw.Trim();
				if (cleaned.StartsWith("~", StringComparison.Ordinal))
					cleaned = cleaned.Substring(1);

				if (cleaned.StartsWith("!", StringComparison.Ordinal) || string.IsNullOrEmpty(cleaned))
					continue;

				if (FactoryPrerequisites.Contains(cleaned))
					continue;

				yield return cleaned;
			}
		}

		public bool ApplyTechLevelOverride(Actor playerActor, string actorType, int techLevel)
		{
			if (playerActor == null || string.IsNullOrWhiteSpace(actorType) || techLevel > 10)
				return false;

			var normalized = RA2CampaignData.NormalizeActorType(actorType);
			if (!playerActor.World.Map.Rules.Actors.TryGetValue(normalized, out var ai))
				return false;

			var buildable = ai.TraitInfoOrDefault<BuildableInfo>();
			if (buildable == null || buildable.Prerequisites == null)
				return false;

			var changed = false;
			foreach (var prereq in ExtractUnlockPrerequisites(buildable.Prerequisites))
			{
				if (grantedSet.Add(prereq))
				{
					grantedPrerequisites.Add(prereq);
					changed = true;
				}
			}

			if (changed)
			{
				RecomputeSyncHash();
				playerActor.TraitOrDefault<TechTree>()?.Update();
			}

			return changed;
		}

		void RecomputeSyncHash()
		{
			var h = 17;
			for (var i = 0; i < grantedPrerequisites.Count; i++)
				h = (h * 31) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(grantedPrerequisites[i]);
			syncHash = h;
		}
	}
}
