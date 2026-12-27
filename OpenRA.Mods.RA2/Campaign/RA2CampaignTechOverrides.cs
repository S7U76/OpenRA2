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
	[Desc("Enforces RA2/YR campaign house TechLevel (1..10) and dynamic Action 106 (SetObjectTechLevel) unlocks/locks on the player tech tree.")]
	public sealed class RA2CampaignTechOverridesInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new RA2CampaignTechOverrides(init.Self);
	}

	public sealed class RA2CampaignTechOverrides : ITechTreePrerequisite, ITechTreeActorFilter, ISync
	{
		static readonly HashSet<string> FactoryPrerequisites = new(StringComparer.OrdinalIgnoreCase)
		{
			"gacnst", "nacnst", "yacnst",
			"gapile", "nahand", "yabrck", "barracks",
			"gaweap", "naweap", "yaweap",
			"gaairc", "gayard", "nayard", "yayard",
			"garefn", "narefn", "yarefn", "refinery"
		};

		readonly Actor playerActor;
		readonly List<string> grantedPrerequisites = new();
		readonly HashSet<string> grantedSet = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<string, int> baseObjectTechLevels = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<string, int> runtimeTechLevelOverrides = new(StringComparer.OrdinalIgnoreCase);
		readonly HashSet<string> disabledOverrideUnlocked = new(StringComparer.OrdinalIgnoreCase);

		int houseTechLevel = 10;
		bool enforceTechLevel;

		[Sync]
		int syncHash;

		public RA2CampaignTechOverrides(Actor self)
		{
			playerActor = self;
		}

		public IEnumerable<string> ProvidesPrerequisites => grantedPrerequisites;

		public int HouseTechLevel => houseTechLevel;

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

				// Never grant the global "disabled" token, which would unintentionally unlock every other ~disabled actor on the map.
				if (cleaned.Equals("disabled", StringComparison.OrdinalIgnoreCase))
					continue;

				if (FactoryPrerequisites.Contains(cleaned))
					continue;

				yield return cleaned;
			}
		}

		public void ConfigureCampaignTechLevel(int missionHouseTechLevel, IReadOnlyDictionary<string, int> objectTechLevels)
		{
			houseTechLevel = Math.Clamp(missionHouseTechLevel, 0, 10);
			baseObjectTechLevels.Clear();
			if (objectTechLevels != null)
			{
				foreach (var kv in objectTechLevels)
				{
					var norm = RA2CampaignData.NormalizeActorType(kv.Key);
					if (!string.IsNullOrEmpty(norm))
						baseObjectTechLevels[norm] = kv.Value;
				}
			}

			enforceTechLevel = true;
			RecomputeSyncHash();
			playerActor?.TraitOrDefault<TechTree>()?.Update();
		}

		public bool IsActorBlocked(string actorKey)
		{
			if (!enforceTechLevel || string.IsNullOrWhiteSpace(actorKey))
				return false;

			var normalized = RA2CampaignData.NormalizeActorType(actorKey);
			if (runtimeTechLevelOverrides.TryGetValue(normalized, out var runtimeTl))
				return runtimeTl < 0 || runtimeTl > houseTechLevel;

			if (playerActor?.World?.Map?.Rules?.Actors != null)
			{
				if (!playerActor.World.Map.Rules.Actors.TryGetValue(normalized, out var ai))
					return false;

				var buildable = ai.TraitInfoOrDefault<BuildableInfo>();
				if (buildable == null)
					return false;

				if (baseObjectTechLevels.TryGetValue(normalized, out var baseTl))
					return baseTl < 0 || baseTl > houseTechLevel;

				if (buildable.TechLevel >= 0)
					return buildable.TechLevel > houseTechLevel;
			}
			else if (baseObjectTechLevels.TryGetValue(normalized, out var baseTl))
			{
				return baseTl < 0 || baseTl > houseTechLevel;
			}

			return false;
		}

		public bool IsActorDisabledOverrideUnlocked(string actorKey)
		{
			if (string.IsNullOrWhiteSpace(actorKey))
				return false;

			var normalized = RA2CampaignData.NormalizeActorType(actorKey);
			return disabledOverrideUnlocked.Contains(normalized);
		}

		public bool ApplyTechLevelOverride(Actor targetPlayerActor, string actorType, int techLevel)
		{
			var actor = targetPlayerActor ?? playerActor;
			if (string.IsNullOrWhiteSpace(actorType))
				return false;

			var normalized = RA2CampaignData.NormalizeActorType(actorType);
			var changed = !runtimeTechLevelOverrides.TryGetValue(normalized, out var prevTl) || prevTl != techLevel;
			runtimeTechLevelOverrides[normalized] = techLevel;
			enforceTechLevel = true;

			var isUnlocked = techLevel >= 0 && techLevel <= houseTechLevel;
			if (isUnlocked)
			{
				if (disabledOverrideUnlocked.Add(normalized))
					changed = true;

				if (actor?.World?.Map?.Rules?.Actors != null &&
					actor.World.Map.Rules.Actors.TryGetValue(normalized, out var ai))
				{
					var buildable = ai.TraitInfoOrDefault<BuildableInfo>();
					if (buildable?.Prerequisites != null)
					{
						foreach (var prereq in ExtractUnlockPrerequisites(buildable.Prerequisites))
						{
							if (grantedSet.Add(prereq))
							{
								grantedPrerequisites.Add(prereq);
								changed = true;
							}
						}
					}
				}
			}
			else
			{
				if (disabledOverrideUnlocked.Remove(normalized))
					changed = true;
			}

			if (changed)
			{
				RecomputeSyncHash();
				actor?.TraitOrDefault<TechTree>()?.Update();
			}

			return changed;
		}

		void RecomputeSyncHash()
		{
			var h = 17;
			h = (h * 31) ^ houseTechLevel;
			for (var i = 0; i < grantedPrerequisites.Count; i++)
				h = (h * 31) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(grantedPrerequisites[i]);
			foreach (var kv in runtimeTechLevelOverrides)
			{
				h = (h * 31) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(kv.Key);
				h = (h * 31) ^ kv.Value;
			}

			syncHash = h;
		}
	}
}
