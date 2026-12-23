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
using System.Collections.ObjectModel;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[TraitLocation(SystemActors.World)]
	[Desc("Retail Red Alert 2 / Yuri's Revenge multiplayer game mode lobby option and build restrictions.")]
	public sealed class RA2GameModeRulesInfo : TraitInfo, ILobbyOptions
	{
		public const string LobbyOptionId = "gamemode";

		[Desc("Lobby option dropdown values (modeId: DisplayName).")]
		public readonly Dictionary<string, string> Modes = new()
		{
			{ "battle", "Battle" },
			{ "freeforall", "Free For All" },
			{ "unholy", "Unholy Alliance" },
			{ "megawealth", "Megawealth" },
			{ "duel", "Duel" },
			{ "meatgrind", "Meat Grinder" },
			{ "navalwar", "Naval War" }
		};

		public readonly string DefaultMode = "battle";

		[Desc("Actors blocked from production in Megawealth (MPMW.ini / MPMWMD.ini TechLevel=11).")]
		public readonly HashSet<string> MegawealthBlockedActors = new(StringComparer.OrdinalIgnoreCase);

		[Desc("Actors blocked from production in Meat Grinder (MPMeat.ini / MPMeatMD.ini TechLevel=11).")]
		public readonly HashSet<string> MeatGrinderBlockedActors = new(StringComparer.OrdinalIgnoreCase);

		[Desc("Actors blocked from production in Naval War (MPNaval.ini / MPNavalMD.ini TechLevel=11).")]
		public readonly HashSet<string> NavalWarBlockedActors = new(StringComparer.OrdinalIgnoreCase);

		IEnumerable<LobbyOption> ILobbyOptions.LobbyOptions(MapPreview map)
		{
			yield return new LobbyOption(
				map,
				LobbyOptionId,
				"Game Mode",
				"Retail multiplayer game mode.",
				false,
				0,
				new ReadOnlyDictionary<string, string>(Modes),
				DefaultMode,
				false);
		}

		public override object Create(ActorInitializer init) => new RA2GameModeRules(init.World, this);
	}

	public sealed class RA2GameModeRules
	{
		readonly RA2GameModeRulesInfo info;
		readonly HashSet<string> blockedActors;

		public string ActiveMode { get; }

		public RA2GameModeRules(World world, RA2GameModeRulesInfo info)
		{
			this.info = info;
			ActiveMode = world.LobbyInfo.GlobalSettings
				.OptionOrDefault(RA2GameModeRulesInfo.LobbyOptionId, info.DefaultMode)
				.Trim()
				.ToLowerInvariant();

			blockedActors = ActiveMode switch
			{
				"megawealth" => info.MegawealthBlockedActors,
				"meatgrind" => info.MeatGrinderBlockedActors,
				"navalwar" => info.NavalWarBlockedActors,
				_ => null
			};
		}

		public bool IsActorBlocked(string actorName)
		{
			return blockedActors != null && !string.IsNullOrEmpty(actorName) && blockedActors.Contains(actorName);
		}
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("Dynamically provides retail Megawealth (MPMW) and Unholy Alliance (MPUnholy) shared prerequisites.")]
	public sealed class RA2GameModePrerequisitesInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new RA2GameModePrerequisites(init.Self);
	}

	public sealed class RA2GameModePrerequisites : ITechTreePrerequisite, ITick
	{
		static readonly string[] Empty = Array.Empty<string>();
		readonly Actor self;
		readonly string mode;
		string[] current = Empty;

		public RA2GameModePrerequisites(Actor self)
		{
			this.self = self;
			mode = self.World.WorldActor.TraitOrDefault<RA2GameModeRules>()?.ActiveMode ?? "battle";
		}

		IEnumerable<string> ITechTreePrerequisite.ProvidesPrerequisites => current;

		void ITick.Tick(Actor self)
		{
			if (mode != "megawealth" && mode != "unholy")
				return;

			var owner = self.Owner;
			if (owner == null)
				return;

			var next = ComputePrerequisites(owner);
			if (next.Length == current.Length && next.SequenceEqual(current, StringComparer.Ordinal))
				return;

			current = next;
			self.TraitOrDefault<TechTree>()?.ActorChanged(self);
		}

		static bool ActorProvidesPrerequisite(ActorInfo info, string prerequisite)
		{
			foreach (var pp in info.TraitInfos<ProvidesPrerequisiteInfo>())
			{
				if (string.Equals(pp.Prerequisite, prerequisite, StringComparison.OrdinalIgnoreCase))
					return true;
			}

			return false;
		}

		string[] ComputePrerequisites(Player owner)
		{
			var granted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			if (mode == "megawealth")
			{
				// MPMW.ini / MPMWMD.ini: Refineries are disabled; War Factory, Shipyard, and Radar unlock from Barracks/Power.
				foreach (var a in self.World.Actors)
				{
					if (a.Owner != owner || a.IsDead || !a.IsInWorld)
						continue;

					switch (a.Info.Name)
					{
						case "gapile":
							granted.Add("garefn");
							granted.Add("refinery");
							break;
						case "nahand":
							granted.Add("narefn");
							granted.Add("refinery");
							break;
						case "yabrck":
							granted.Add("yarefn");
							granted.Add("refinery");
							break;
						default:
							if (ActorProvidesPrerequisite(a.Info, "barracks"))
								granted.Add("refinery");
							break;
					}
				}
			}
			else if (mode == "unholy")
			{
				// MPUnholy.ini / MPUnholyMD.ini: Refineries, War Factories, and Radars share cross-faction prerequisites (including 4th+ mod sides).
				var hasRefinery = false;
				var hasFactory = false;
				var hasRadar = false;
				foreach (var a in self.World.Actors)
				{
					if (a.Owner != owner || a.IsDead || !a.IsInWorld)
						continue;

					switch (a.Info.Name)
					{
						case "garefn":
						case "narefn":
						case "yarefn":
							hasRefinery = true;
							break;
						case "gaweap":
						case "naweap":
						case "yaweap":
							hasFactory = true;
							break;
						case "gaairc":
						case "amrad":
						case "naradr":
						case "yapsis":
							hasRadar = true;
							break;
						default:
							if (!hasRefinery && ActorProvidesPrerequisite(a.Info, "refinery"))
								hasRefinery = true;
							if (!hasFactory && ActorProvidesPrerequisite(a.Info, "factory"))
								hasFactory = true;
							if (!hasRadar && ActorProvidesPrerequisite(a.Info, "radar"))
								hasRadar = true;
							break;
					}
				}

				if (hasRefinery)
				{
					granted.Add("refinery");
					granted.Add("garefn");
					granted.Add("narefn");
					granted.Add("yarefn");
				}

				if (hasFactory)
				{
					granted.Add("factory");
					granted.Add("gaweap");
					granted.Add("naweap");
					granted.Add("yaweap");
				}

				if (hasRadar)
				{
					granted.Add("radar");
					granted.Add("naradr");
					granted.Add("yapsis");
				}
			}

			return granted.Count == 0 ? Empty : granted.OrderBy(s => s, StringComparer.Ordinal).ToArray();
		}
	}
}
