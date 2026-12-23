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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.AI
{
	public readonly struct RA2EnemyThreatProfile
	{
		public readonly int AirUnits;
		public readonly int HeavyArmor;
		public readonly int Infantry;
		public readonly int BaseDefenses;
		public readonly int Superweapons;
		public readonly int Harvesters;

		public RA2EnemyThreatProfile(int airUnits, int heavyArmor, int infantry, int baseDefenses, int superweapons, int harvesters)
		{
			AirUnits = airUnits;
			HeavyArmor = heavyArmor;
			Infantry = infantry;
			BaseDefenses = baseDefenses;
			Superweapons = superweapons;
			Harvesters = harvesters;
		}
	}

	/// <summary>
	/// Ultimate OpenRA2 AI strategic controller (active only for ra2_ultimate).
	/// Full-map enemy threat analysis, continuous zero-unspent-cash counter-production across all queues,
	/// early neutral tech building capture rush, and anti-spy/anti-engineer base guard patrols.
	/// Combined-arms Deathball waves with weakest-flank routing, dedicated Harvester Raid squads,
	/// Focus Fire target prioritization, and damaged expensive-unit retreat-to-repair / Yuri Grinder salvage.
	/// Superweapon combos, preemptive Force Shield, and radial superweapon dodging.
	/// Allied 2v2/1v2 coordination (ally defense + synchronized pushes), smart Battle Fortress / IFV loading,
	/// Nighthawk rear-base drops, island-aware Amphibious/Naval operations, and minute 2-3 Early Rush pressure.
	/// </summary>
	public sealed partial class RA2UltimateController
	{
		const int MacroTickInterval = 20;
		const int GuardTickInterval = 75;
		const int MicroTickInterval = 22;
		const int WaveTickInterval = 35;
		const int DodgeTickInterval = 15;
		const int TransportTickInterval = 40;
		const int MinDeathballSize = 10;
		const int AggressiveDeathballSize = 6;
		const int EarlyRushMinTick = 2600;
		const int EarlyRushMaxTick = 11250;
		const int EarlyRushSquadSize = 4;
		const int MaxHarvesterRaiders = 4;
		const int RetreatHpPercent = 38;
		const int GrinderSalvageHpPercent = 25;
		const int RejoinHpPercent = 80;

		static readonly HashSet<string> KnownAirUnits = new(StringComparer.OrdinalIgnoreCase)
		{
			"orca", "beag", "zep", "schp", "jumpjet", "disk", "shad", "hornet"
		};

		static readonly HashSet<string> KnownHeavyArmor = new(StringComparer.OrdinalIgnoreCase)
		{
			"apoc", "bfrt", "sref", "mgtk", "htnk", "mtnk", "ttnk", "ltnk", "mind", "tele", "tnkd", "robo", "v3"
		};

		static readonly HashSet<string> KnownAntiAirVehicles = new(StringComparer.OrdinalIgnoreCase)
		{
			"fv", "htk", "ytnk", "aegis"
		};

		static readonly HashSet<string> KnownSiegeVehicles = new(StringComparer.OrdinalIgnoreCase)
		{
			"sref", "v3", "schp", "zep", "tele", "disk", "dred", "carrier"
		};

		static readonly HashSet<string> KnownEliteArmor = new(StringComparer.OrdinalIgnoreCase)
		{
			"apoc", "bfrt", "mgtk", "sref", "mind", "ttnk", "tnkd", "htnk", "mtnk", "ltnk"
		};

		static readonly HashSet<string> KnownAntiInfantryVehicles = new(StringComparer.OrdinalIgnoreCase)
		{
			"ytnk", "htk", "fv", "mgtk", "dron"
		};

		static readonly HashSet<string> KnownAntiAirInfantry = new(StringComparer.OrdinalIgnoreCase)
		{
			"ggi", "flakt", "init"
		};

		static readonly HashSet<string> KnownAntiInfantryInfantry = new(StringComparer.OrdinalIgnoreCase)
		{
			"snipe", "deso", "virus", "yuri", "tany", "boris"
		};

		static readonly HashSet<string> KnownAntiArmorInfantry = new(StringComparer.OrdinalIgnoreCase)
		{
			"cleg", "ggi", "yuri", "deso", "shk", "brute", "boris", "yuripr"
		};

		static readonly HashSet<string> KnownHeroes = new(StringComparer.OrdinalIgnoreCase)
		{
			"tany", "boris", "yuripr", "yuriprime", "ivan", "ccomand", "civan"
		};

		static readonly HashSet<string> KnownBaseGuards = new(StringComparer.OrdinalIgnoreCase)
		{
			"adog", "dog", "brute"
		};

		static readonly HashSet<string> KnownEngineers = new(StringComparer.OrdinalIgnoreCase)
		{
			"engineer", "sengineer", "yeng"
		};

		static readonly HashSet<string> KnownRaiderUnits = new(StringComparer.OrdinalIgnoreCase)
		{
			"mgtk", "dron", "ltnk", "fv", "htk", "jumpjet", "orca", "beag", "mtnk", "htnk", "ytnk"
		};

		static readonly HashSet<string> KnownEarlyRushUnits = new(StringComparer.OrdinalIgnoreCase)
		{
			"mtnk", "htnk", "ltnk", "fv", "htk", "ytnk", "dron", "jumpjet", "mgtk"
		};

		static readonly HashSet<string> KnownAmphibiousTransports = new(StringComparer.OrdinalIgnoreCase)
		{
			"lcrf", "sapc", "yhvr"
		};

		static readonly HashSet<string> KnownNavalCombatUnits = new(StringComparer.OrdinalIgnoreCase)
		{
			"dest", "aegis", "carrier", "sub", "ssub", "dred", "bsbc", "sqd", "dlph", "cdest"
		};

		static readonly HashSet<string> HighPriorityFocusTargets = new(StringComparer.OrdinalIgnoreCase)
		{
			"bfrt", "apoc", "sref", "mgtk", "mind", "tele", "zep", "disk", "v3", "dred", "carrier",
			"tany", "boris", "yuripr", "gacnst", "nacnst", "yacnst", "namisl", "gaweat", "gacsph", "nairon", "yappd", "yagntc"
		};

		enum WavePhase
		{
			Staging,
			Flanking,
			Assaulting
		}

		enum TransportOpState
		{
			Loading,
			Inserting,
			Unloading,
			Returning
		}

		sealed class TransportMission
		{
			public TransportOpState State = TransportOpState.Loading;
			public CPos? DropCell;
			public int StateEnteredTick;
		}

		readonly World world;
		readonly Player player;
		readonly RA2SkirmishAiModule context;
		readonly PlayerResources playerResources;
		readonly HashSet<uint> guardActorIds = new();
		readonly HashSet<uint> raiderActorIds = new();
		readonly HashSet<uint> retreatingActorIds = new();
		readonly HashSet<uint> deathballActorIds = new();
		readonly HashSet<uint> earlyRushActorIds = new();
		readonly HashSet<uint> transportReservedIds = new();
		readonly Dictionary<uint, TransportMission> transportMissions = new();
		readonly Dictionary<uint, (uint TargetId, int IssuedTick)> lastFocusOrders = new();
		readonly Dictionary<uint, (uint TransportId, int IssuedTick)> lastBoardOrders = new();

		int macroCountdown;
		int guardCountdown;
		int microCountdown;
		int waveCountdown;
		int dodgeCountdown;
		int transportCountdown;
		int islandCheckTick = -10000;
		int nextNighthawkBuildTick;
		bool cachedEnemyLandUnreachable;
		bool earlyRushLaunched;
		WavePhase wavePhase = WavePhase.Staging;
		CPos? waveFlankWaypoint;
		CPos? waveAssaultTarget;
		Player primaryTargetEnemy;
		int wavePhaseEnteredTick;

		public RA2EnemyThreatProfile LastThreatProfile { get; private set; }
		public int DeathballCount => deathballActorIds.Count;
		public int RaiderCount => raiderActorIds.Count;
		public int RetreatingCount => retreatingActorIds.Count;
		public bool IsAttacking => wavePhase != WavePhase.Staging;
		public CPos? CurrentAssaultTarget => waveAssaultTarget;
		public Player CurrentTargetEnemy => primaryTargetEnemy;
		public bool IsEnemyLandUnreachable => cachedEnemyLandUnreachable;
		public bool EarlyRushLaunched => earlyRushLaunched;
		public int ActiveTransportMissionCount => transportMissions.Count;

		public RA2UltimateController(World world, Player player, RA2SkirmishAiModule context)
		{
			this.world = world;
			this.player = player;
			this.context = context;
			playerResources = player.PlayerActor.TraitOrDefault<PlayerResources>();
			macroCountdown = 15 + (int)(player.PlayerActor.ActorID % 11);
			guardCountdown = 55 + (int)(player.PlayerActor.ActorID % 17);
			microCountdown = 20 + (int)(player.PlayerActor.ActorID % 13);
			waveCountdown = 30 + (int)(player.PlayerActor.ActorID % 19);
			dodgeCountdown = 10 + (int)(player.PlayerActor.ActorID % 7);
			transportCountdown = 35 + (int)(player.PlayerActor.ActorID % 13);
		}

		public bool IsReservedGuard(uint actorId) => guardActorIds.Contains(actorId);

		public bool IsReservedUnit(uint actorId) =>
			guardActorIds.Contains(actorId)
			|| raiderActorIds.Contains(actorId)
			|| retreatingActorIds.Contains(actorId)
			|| deathballActorIds.Contains(actorId)
			|| earlyRushActorIds.Contains(actorId)
			|| transportReservedIds.Contains(actorId);

		public void TriggerImmediateWavePush()
		{
			if (wavePhase == WavePhase.Staging && deathballActorIds.Count >= AggressiveDeathballSize)
			{
				wavePhase = WavePhase.Flanking;
				wavePhaseEnteredTick = world.WorldTick;
			}
		}

		public void Tick(IBot bot)
		{
			var rules = context.Dataset?.Rules;
			if (rules == null)
				return;

			if (--macroCountdown <= 0)
			{
				macroCountdown = MacroTickInterval;
				LastThreatProfile = AnalyzeEnemyThreats(rules);
				TickCounterProduction(bot, rules, LastThreatProfile);
			}

			if (--guardCountdown <= 0)
			{
				guardCountdown = GuardTickInterval;
				ManageBaseGuards(bot, rules);
			}

			if (--microCountdown <= 0)
			{
				microCountdown = MicroTickInterval;
				ManageDamagedRetreat(bot, rules);
				ApplyFocusFire(bot, rules);
			}

			if (--transportCountdown <= 0)
			{
				transportCountdown = TransportTickInterval;
				UpdateIslandDetection(rules);
				transportReservedIds.Clear();
				ManageCombatTransportLoading(bot, rules);
				ManageNighthawkDrops(bot, rules);
				ManageAmphibiousAssaults(bot, rules);
				ManageNavalFleet(bot, rules);
			}

			if (--waveCountdown <= 0)
			{
				waveCountdown = WaveTickInterval;
				ManageEarlyRush(bot, rules);
				ManageAirStrikes(bot, rules);
				ManageHarvesterRaids(bot, rules);
				ManageDeathballWaves(bot, rules);
			}

			if (--dodgeCountdown <= 0)
			{
				dodgeCountdown = DodgeTickInterval;
				ManageSuperweaponDodging(bot);
			}
		}
	}
}
