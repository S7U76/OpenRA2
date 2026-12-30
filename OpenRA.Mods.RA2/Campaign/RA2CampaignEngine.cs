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
using System.Text;
using OpenRA.Activities;
using OpenRA.Effects;
using OpenRA.Graphics;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.AI;
using OpenRA.Mods.RA2.Effects;
using OpenRA.Mods.RA2.Traits.AresPhobos;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Campaign
{
	[TraitLocation(SystemActors.World)]
	[Desc("Deterministic data-driven Red Alert 2 (1.006) campaign engine. " +
		"Reads campaign.ini from the map package and executes original Triggers, Tags, Events, Actions, " +
		"Teams, TaskForces, Scripts, and AITriggers. Loaded only on campaign maps via campaign-rules.yaml.")]
	public sealed class RA2CampaignEngineInfo : TraitInfo
	{
		public readonly string CampaignFile = "campaign.ini";
		public readonly string CampaignSide = "Allies";
		public readonly string LoadScreenImage = "";
		public readonly string LoadScreenPalette = "";
		public readonly string LoadMessage = "";
		public readonly string LoadBriefing = "";
		public readonly int BriefLocX = 20;
		public readonly int BriefLocY = 20;
		public readonly string RankTitle = "";

		public override object Create(ActorInitializer init) => new RA2CampaignEngine(init.World, this);
	}

	public sealed partial class RA2CampaignEngine : ITick, IWorldLoaded, IResolveOrder, ISync, IWorldInputBlocker
	{
		sealed class TriggerRuntime
		{
			public readonly CampaignTriggerData Data;
			public bool Enabled;
			public bool Destroyed;
			public bool HasFired;
			public int EnabledTick;
			public int LastFiredTick = -1;
			public bool[] EventLatched;
			public int[] EventDelayTicks;

			public TriggerRuntime(CampaignTriggerData data, bool enabled)
			{
				Data = data;
				Enabled = enabled;
				EventLatched = new bool[data.Events.Count];
				EventDelayTicks = new int[data.Events.Count];
			}
		}

		sealed class ActiveTeam
		{
			public int Id;
			public CampaignTeamTypeData TeamType;
			public CampaignScriptData Script;
			public Player Owner;
			public readonly List<Actor> Members = new();
			public int StepIndex;
			public int StepStartedTick;
			public int StepWaitUntilTick;
			public bool StepIssued;
			public int CreatedTick;
			public bool IsTransportTeam;
			public Actor TransportActor;
			public Actor StepTargetActor;
			public readonly List<Actor> TransportActors = new();
			public readonly List<Actor> PendingPassengers = new();
			public bool Disbanded;
		}

		readonly World world;
		readonly RA2CampaignEngineInfo info;
		WorldRenderer worldRenderer;
		RA2CampaignData data;

		public RA2CampaignData Data => data;
		public RA2CampaignEngineInfo Info => info;
		public CampaignDifficulty Difficulty { get; private set; } = CampaignDifficulty.Normal;
		public bool InputLocked { get; private set; }
		bool IWorldInputBlocker.IsWorldInputBlocked => InputLocked;
		public int StagedOffMapActorCount => stagedOffMapActors.Count;
		public bool IsActorStagedOffMap(Actor actor) => actor != null && stagedOffMapActors.Contains(actor);
		public const int ClassicEventTicksPerUnit = 15;
		public int TicksPerCampaignSecond => TicksPerSecondForTimestep(world?.Timestep ?? 40);

		public static int TicksPerSecondForTimestep(int timestepMs)
		{
			var step = Math.Max(1, timestepMs);
			return Math.Max(15, (1000 + step / 2) / step);
		}
		public Player HumanPlayer { get; private set; }
		public string NextMission => data?.NextMission ?? "";
		public bool HasFreeRadar => data?.FreeRadar ?? false;

		// Optional callbacks for thin Lua override layer (mission.lua) and campaign UI
		public event Action<string, string> OnTriggerFired;
		public event Action<string, string> OnTextMessage;
		public event Action<bool> OnMissionEnded;
		public event Action<string> OnPlayIngameMovie;
		public event Action<string> OnPlayFullscreenMovie;
		public event Action<int> OnChronoScreenEffect;
		public event Action<string> OnDiagnosticWarning;

		public static readonly HashSet<int> SupportedEventTypes = new()
		{
			0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28,
			29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 53, 54,
			55, 56, 57, 58, 59, 60, 61, 62, 63, 64, 65, 66, 70, 71,
			500, 501, 502, 503, 504, 505, 506, 507, 508, 509, 510, 511,
			512, 513, 514, 515, 516, 517, 518, 519, 520, 521, 522, 523,
			524, 525, 526, 527, 528, 529, 530, 531, 532, 533, 534, 535,
			600, 601, 602, 603, 604, 605, 606
		};

		public static readonly HashSet<int> SupportedActionTypes = new()
		{
			0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26,
			27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 40, 41, 42, 44, 46, 47, 48, 51, 53, 54, 55, 56, 57,
			60, 61, 62, 63, 67, 68, 69, 70, 71, 72, 73, 74, 75, 77, 78, 80, 81, 82, 83, 84, 88, 89, 90, 91, 95,
			98, 99, 100, 101, 102, 103, 104, 105, 106, 107, 108, 111, 112, 113, 114, 115, 116, 117, 118, 119,
			120, 121, 122, 125, 127, 128, 129, 130, 131, 132, 135, 136, 137, 139,
			146, 147, 148, 149, 150, 151, 152, 153, 154,
			500, 501, 502, 503, 504, 505, 506, 510, 511,
			600, 601, 602, 603, 604, 605
		};

		public static readonly HashSet<int> SupportedScriptActions = new()
		{
			0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27,
			29, 30, 31, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 53, 54, 55,
			56, 57, 58, 59, 60, 61, 62, 63, 64,
			71, 72, 73, 74, 75, 76,
			10000, 10001, 10002, 10003, 10004, 10050, 10051, 10052, 10053, 10100, 10101,
			12000, 12001, 12002, 12003, 14000, 14001, 16000, 16001,
			18000, 18001, 18002, 18003, 18004, 18005, 18006, 18007
		};

		public readonly struct TriggerSnapshot
		{
			public readonly string Id;
			public readonly string Name;
			public readonly string House;
			public readonly bool Enabled;
			public readonly bool Destroyed;
			public readonly bool HasFired;
			public readonly int RepeatMode;
			public readonly string EventsSummary;
			public readonly string ActionsSummary;
			public readonly string BlockingReason;

			public TriggerSnapshot(string id, string name, string house, bool enabled, bool destroyed, bool hasFired,
				int repeatMode, string eventsSummary, string actionsSummary, string blockingReason)
			{
				Id = id;
				Name = name;
				House = house;
				Enabled = enabled;
				Destroyed = destroyed;
				HasFired = hasFired;
				RepeatMode = repeatMode;
				EventsSummary = eventsSummary;
				ActionsSummary = actionsSummary;
				BlockingReason = blockingReason;
			}
		}

		public readonly struct ActiveTeamSnapshot
		{
			public readonly int Id;
			public readonly string TeamName;
			public readonly string OwnerName;
			public readonly string ScriptName;
			public readonly int StepIndex;
			public readonly int TotalSteps;
			public readonly int CurrentStepAction;
			public readonly int MemberCount;
			public readonly bool IsTransport;
			public readonly int CargoCount;
			public readonly int StuckTicks;

			public ActiveTeamSnapshot(int id, string teamName, string ownerName, string scriptName, int stepIndex,
				int totalSteps, int currentStepAction, int memberCount, bool isTransport, int cargoCount, int stuckTicks)
			{
				Id = id;
				TeamName = teamName;
				OwnerName = ownerName;
				ScriptName = scriptName;
				StepIndex = stepIndex;
				TotalSteps = totalSteps;
				CurrentStepAction = currentStepAction;
				MemberCount = memberCount;
				IsTransport = isTransport;
				CargoCount = cargoCount;
				StuckTicks = stuckTicks;
			}
		}

		readonly List<string> recentTriggerLog = new();
		readonly List<string> recentWarnings = new();
		readonly HashSet<string> seenWarnings = new(StringComparer.OrdinalIgnoreCase);
		public IReadOnlyList<string> RecentTriggerLog => recentTriggerLog;
		public IReadOnlyList<string> RecentWarnings => recentWarnings;

		static List<string> cachedArtMovies;

		readonly Dictionary<string, Player> playersByHouseName = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<string, Player> playersByCountry = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<int, Player> playersByHouseIndex = new();
		readonly Dictionary<Player, CampaignHouseData> houseDataByPlayer = new();

		readonly Dictionary<string, TriggerRuntime> triggers = new(StringComparer.OrdinalIgnoreCase);
		readonly List<TriggerRuntime> triggerOrder = new();
		readonly Queue<TriggerRuntime> pendingImmediateTriggers = new();
		readonly Dictionary<string, List<TriggerRuntime>> triggersByTag = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<string, string> primaryTagByTriggerId = new(StringComparer.OrdinalIgnoreCase);

		readonly Dictionary<uint, string> actorTags = new();
		readonly Dictionary<string, HashSet<uint>> actorsByTag = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<uint, UnitStance> sleepingActors = new();
		readonly HashSet<Player> housesStartedWithConYard = new();
		readonly Dictionary<Player, int> aiNextBaseNodeTick = new();
		readonly Dictionary<int, bool> localVars = new();
		readonly Dictionary<int, bool> globalVars = new();
		readonly Dictionary<int, int> localIntVars = new();
		readonly Dictionary<int, int> globalIntVars = new();
		readonly Dictionary<uint, CPos> lastActorCellForCellTags = new();
		readonly List<(Player Owner, string Type, CPos Location)> initialStartingBuildings = new();
		readonly List<ActiveCampaignStorm> activeCampaignStorms = new();
		readonly Dictionary<Player, int> houseBuildingsDestroyed = new();
		readonly Dictionary<Player, int> houseUnitsDestroyed = new();
		readonly Dictionary<Player, int> superweaponTargetWaypoints = new();
		readonly Dictionary<Player, int> superweaponTargetClasses = new();
		readonly List<Actor> pendingReleasedSquids = new();
		readonly Dictionary<uint, CPos> assignedExitEdgeCells = new();
		readonly Dictionary<uint, Player> pendingOwnerChanges = new();
		readonly List<Actor> pendingAddedActors = new();

		void TransferActorOwner(Actor actor, Player newOwner)
		{
			if (actor == null || actor.IsDead || newOwner == null || GetEffectiveOwner(actor) == newOwner)
				return;

			pendingOwnerChanges[actor.ActorID] = newOwner;
			actorCountsDirty = true;
			actor.ChangeOwner(newOwner);
		}

		Player GetEffectiveOwner(Actor actor)
		{
			if (actor == null)
				return null;

			return pendingOwnerChanges.TryGetValue(actor.ActorID, out var pending) ? pending : actor.Owner;
		}

		public void RegisterPendingSquidRelease(Actor squid)
		{
			if (squid != null && !squid.IsDead && !pendingReleasedSquids.Contains(squid))
				pendingReleasedSquids.Add(squid);
		}

		public void UnregisterPendingSquidRelease(Actor squid)
		{
			if (squid != null)
				pendingReleasedSquids.Remove(squid);
		}

		sealed class ActiveCampaignStorm
		{
			public CPos Center;
			public int RemainingStrikes;
			public int NextStrikeTick;
		}

		readonly HashSet<Player> productionEnabledHouses = new();
		readonly HashSet<Player> autoCreateEnabledHouses = new();
		readonly HashSet<Player> discoveredHouses = new();
		readonly Dictionary<Player, int> houseAttackThresholds = new();
		readonly Dictionary<Player, int> housePowerThresholds = new();
		readonly List<(int Y, string TagId)> hLineCellTags = new();
		readonly List<(int X, string TagId)> vLineCellTags = new();
		readonly Dictionary<Player, int> aiNextTeamTick = new();
		readonly Dictionary<string, int> teamTypeActiveCount = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<string, List<Actor>> aiSpawnedActorsByTeamType = new(StringComparer.OrdinalIgnoreCase);
		readonly List<ActiveTeam> activeTeams = new();
		readonly List<Actor> stagedOffMapActors = new();
		readonly HashSet<CPos> tickSpawnReservedVehicles = new();
		readonly Dictionary<CPos, int> tickSpawnReservedInfantry = new();
		readonly Dictionary<int, ISound> ambientSoundsByWaypoint = new();
		readonly Queue<string> evaSpeechQueue = new();
		ISound activeEvaSpeech;
		public bool IsPlayingIngameMovie { get; set; }

		readonly Dictionary<Player, int> cachedHouseFactories = new();
		readonly Dictionary<Player, int> cachedHouseBuildings = new();
		readonly Dictionary<Player, int> cachedHouseNavalUnits = new();
		readonly Dictionary<Player, int> cachedHouseLandUnits = new();
		readonly Dictionary<Player, int> cachedHouseMobileAndAir = new();
		readonly HashSet<(Player Owner, string Type)> cachedOwnerActorTypes = new();
		readonly HashSet<string> cachedGlobalActorTypes = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<(Player Owner, string Type), int> cachedOwnerActorTypeCounts = new();
		readonly Dictionary<string, int> cachedGlobalActorTypeCounts = new(StringComparer.OrdinalIgnoreCase);
		bool actorCountsDirty = true;
		int actorCountsRefreshTick = -1;

		int radarBlackoutRemainingTicks;
		int chronoScreenEffectRemainingTicks;
		int chronoScreenEffectTotalTicks;
		int campaignAmbientLight = 100;
		int civiliansEvacuatedCount;
		bool anyCratePickedUp;
		bool allowWinFlag;

		public bool IsRadarBlackedOut => radarBlackoutRemainingTicks > 0;
		public int ChronoScreenEffectRemainingTicks => chronoScreenEffectRemainingTicks;
		public int ChronoScreenEffectTotalTicks => chronoScreenEffectTotalTicks;

		const int MaxAiHouseMobileUnits = 60;

		int currentTick;
		int nextTeamId = 1;
		bool initialized;
		bool missionEnded;

		// Mission countdown timer (Actions 23/24/25/27/103, Event 14)
		bool missionTimerActive;
		bool missionTimerRunning;
		int missionTimerTicks;
		string missionTimerText = "Time Remaining";
		LabelWidget missionTimerWidget;

		// Smooth camera pan state for Action 48 (MoveCameraToWaypoint); UI-only, never affects sync.
		WPos? cameraPanTarget;
		int cameraPanSpeed = 2;
		int2? cameraPanLastCenter;

		// Deferred Action 40 LocalSize bounds when a locked cutscene shifts LocalSize to a disjoint region
		// before Action 112/48 jumps the camera and Action 51 reshrouds the destination.
		(int X, int Y, int W, int H)? pendingLocalSizeBounds;

		[Sync]
		int syncHash;

		public RA2CampaignEngine(World world, RA2CampaignEngineInfo info)
		{
			this.world = world;
			this.info = info;
		}

		void IWorldLoaded.WorldLoaded(World w, WorldRenderer wr)
		{
			worldRenderer = wr;

			// Determine difficulty from lobby dropdown (easy / normal / hard)
			var diffStr = w.LobbyInfo.GlobalSettings.OptionOrDefault("difficulty", "normal");
			Difficulty = diffStr.ToLowerInvariant() switch
			{
				"easy" => CampaignDifficulty.Easy,
				"hard" => CampaignDifficulty.Hard,
				_ => CampaignDifficulty.Normal
			};

			if (!w.Map.Package.Contains(info.CampaignFile))
				return;

			using (var stream = w.Map.Package.GetStream(info.CampaignFile))
				data = RA2CampaignData.Load(stream, w.Map.MapSize.X, w.Map.MapSize.Y);

			BackfillMapLocalBuildingTypes();
			InitializeHousesAndCredits();
			InitializeVariablesAndTriggers();
			BindPlacedActors();

			if (data.InitialLocalSize is { } initLocal)
				ApplyLocalSizeBounds(initLocal.X, initLocal.Y, initLocal.Width, initLocal.Height);

			if (worldRenderer != null && data.HomeCell >= 0 && data.Waypoints.TryGetValue(data.HomeCell, out var homeCell))
				worldRenderer.Viewport.Center(world.Map.CenterOfCell(homeCell));

			initialized = true;
			RecomputeSyncHash();
		}

		void FlushPendingLocalSizeBounds()
		{
			if (pendingLocalSizeBounds is not { } pending)
				return;

			pendingLocalSizeBounds = null;
			ApplyLocalSizeBounds(pending.X, pending.Y, pending.W, pending.H);
		}

		void ApplyCampaignLocalSizeBounds(int x, int y, int w, int h)
		{
			if (worldRenderer == null || w <= 0 || h <= 0)
				return;

			var usable = world.Map.UsableBounds;
			if (InputLocked && !(x <= usable.Left && x + w >= usable.Right && y * 2 <= usable.Top && (y + h) * 2 >= usable.Bottom))
			{
				var camTop = Math.Max(0, usable.Top - 6);
				var u0 = Math.Clamp(x, usable.Left, Math.Max(usable.Left, usable.Right - 1));
				var v0 = Math.Clamp(y * 2 - 5, camTop, Math.Max(camTop, usable.Bottom - 2));
				var u1 = Math.Clamp(x + w, u0 + 1, usable.Right);
				var v1 = Math.Clamp((y + h) * 2 + 3, v0 + 1, Math.Max(v0 + 1, usable.Bottom - 1));
				var camCell = world.Map.CellContaining(worldRenderer.Viewport.CenterPosition).ToMPos(world.Map);
				if (camCell.U < u0 || camCell.U > u1 || camCell.V < v0 || camCell.V > v1)
				{
					pendingLocalSizeBounds = (x, y, w, h);
					return;
				}
			}

			pendingLocalSizeBounds = null;
			ApplyLocalSizeBounds(x, y, w, h);
		}

		void ApplyLocalSizeBounds(int x, int y, int w, int h)
		{
			if (worldRenderer == null || w <= 0 || h <= 0)
				return;

			pendingLocalSizeBounds = null;

			// Classic RA2/YR LocalSize (x, y, w, h) uses doubled vertical coordinates (reqV0 = y * 2, reqV1 = (y + h) * 2).
			// When Action 40 expands LocalSize to cover the full playable map (e.g. yr-soviet-03 Part 2 (2,6,56,73) -> 2..58, 12..158
			// matching UsableBounds), clear dynamic bounds so OpenRA restores native ProjectedCameraTopLeft (UsableBounds.Top - 6),
			// giving tall elevated northern structures (e.g. Psychic Dominator yappet) full camera headroom with zero top clipping.
			var usable = world.Map.UsableBounds;
			if (x <= usable.Left && x + w >= usable.Right && y * 2 <= usable.Top && (y + h) * 2 >= usable.Bottom)
			{
				worldRenderer.Viewport.ClearDynamicBounds();
				return;
			}

			// For genuine sub-regions (e.g. yr-soviet-01 Dinosaur Island / Part 3, yr-soviet-03 Part 1),
			// preserve the classic 5-row top headroom (y * 2 - 5) clamped to camera top (UsableBounds.Top - 6).
			var camTop = Math.Max(0, usable.Top - 6);
			var u0 = Math.Clamp(x, usable.Left, Math.Max(usable.Left, usable.Right - 1));
			var v0 = Math.Clamp(y * 2 - 5, camTop, Math.Max(camTop, usable.Bottom - 2));
			var u1 = Math.Clamp(x + w, u0 + 1, usable.Right);
			var v1 = Math.Clamp((y + h) * 2 + 3, v0 + 1, Math.Max(v0 + 1, usable.Bottom - 1));
			worldRenderer.Viewport.SetDynamicBounds(new PPos(u0, v0), new PPos(u1, v1));
		}

		public static bool ShouldEvaluateImmediatelyOnEnable(CampaignTriggerData trigger)
		{
			if (trigger == null || trigger.Events.Count == 0)
				return false;

			var hasImmediateEvent = false;
			for (var i = 0; i < trigger.Events.Count; i++)
			{
				var ev = trigger.Events[i];
				if (ev.Type == 8 || ((ev.Type == 13 || ev.Type == 66) && ev.Param2Int <= 0))
					hasImmediateEvent = true;
				else if (((ev.Type == 13 || ev.Type == 66) && ev.Param2Int > 0) || ev.Type == 51)
					return false;
			}

			return hasImmediateEvent;
		}

		public static WPos StepCameraPan(WPos current, WPos target, int speedParam, out bool reached)
		{
			var stepDist = speedParam switch
			{
				<= 1 => 384,
				2 => 640,
				3 => 1024,
				4 => 1408,
				_ => 1792
			};

			var delta = target - current;
			var dist = delta.HorizontalLength;
			if (dist <= stepDist)
			{
				reached = true;
				return target;
			}

			reached = false;
			var nextX = current.X + (int)((long)delta.X * stepDist / dist);
			var nextY = current.Y + (int)((long)delta.Y * stepDist / dist);
			return new WPos(nextX, nextY, current.Z);
		}

		void StartCameraPan(WPos target, int speedParam)
		{
			if (worldRenderer == null)
				return;

			cameraPanTarget = target;
			cameraPanSpeed = speedParam;
			cameraPanLastCenter = worldRenderer.Viewport.CenterLocation;
		}

		void CancelCameraPan()
		{
			cameraPanTarget = null;
			cameraPanLastCenter = null;
		}

		void TickCameraPan()
		{
			if (worldRenderer == null || cameraPanTarget is not { } target)
				return;

			var vp = worldRenderer.Viewport;
			if (!InputLocked && cameraPanLastCenter is { } prev && vp.CenterLocation != prev)
			{
				CancelCameraPan();
				return;
			}

			var before = vp.CenterLocation;
			var next = StepCameraPan(vp.CenterPosition, target, cameraPanSpeed, out var reached);
			vp.Center(next);
			if (reached || vp.CenterLocation == before)
				CancelCameraPan();
			else
				cameraPanLastCenter = vp.CenterLocation;
		}

		void BackfillMapLocalBuildingTypes()
		{
			// Already-imported campaign.ini files created before map-local [BuildingTypes] merging
			// only contain rules*.ini entries (0..401 in YR). Append any map-local building types
			// (e.g. capowr01..08 in yr-allies-01, gapowra..f in yr-soviet-01) deterministically so
			// Event 32/57 (BuildingExists/BuildingDoesNotExist) resolves their indices immediately.
			if (data == null || data.BuildingTypeByIndex.Count == 0)
				return;

			var existing = new HashSet<string>(data.BuildingTypeByIndex.Values, StringComparer.OrdinalIgnoreCase);
			var nextIdx = data.BuildingTypeByIndex.Keys.Max() + 1;
			var extras = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var node in world.Map.ActorDefinitions)
			{
				var actorType = RA2CampaignData.NormalizeActorType(node.Value.Value);
				if (string.IsNullOrEmpty(actorType) || existing.Contains(actorType))
					continue;
				if (!world.Map.Rules.Actors.TryGetValue(actorType, out var ai) || !ai.HasTraitInfo<BuildingInfo>())
					continue;
				extras.Add(actorType);
			}

			foreach (var extra in extras)
				data.BuildingTypeByIndex[nextIdx++] = extra;
		}

		void InitializeHousesAndCredits()
		{
			foreach (var kv in data.HousesByIndex)
			{
				var hd = kv.Value;
				var player = world.Players.FirstOrDefault(p =>
					p.InternalName.Equals(hd.OpenRAPlayerName, StringComparison.OrdinalIgnoreCase) ||
					p.InternalName.Equals(hd.Name, StringComparison.OrdinalIgnoreCase));

				if (player == null)
					continue;

				playersByHouseName[hd.Name] = player;
				playersByHouseIndex[hd.Index] = player;
				if (!string.IsNullOrEmpty(hd.Country))
					playersByCountry[hd.Country] = player;
				houseDataByPlayer[player] = hd;

				// Repair legacy map.yaml fallback gray (#C8C8C8) when campaign.ini specifies a named campaign color
				// such as SovietLoad (Red), AlliedLoad (Blue), YuriLoad/Purple2/Purple3 (Purple), DarkSky, or NeonGreen.
				if (player.Color.R == 0xC8 && player.Color.G == 0xC8 && player.Color.B == 0xC8 &&
					TryResolveCampaignHouseColor(hd.Color, out var resolvedColor) &&
					(resolvedColor.R != 0xC8 || resolvedColor.G != 0xC8 || resolvedColor.B != 0xC8))
				{
					player.OverrideColor(resolvedColor);
					worldRenderer?.UpdatePalettesForPlayer(player.InternalName, resolvedColor, true);
				}

				if (hd.Name.Equals(data.PlayerHouse, StringComparison.OrdinalIgnoreCase) || (HumanPlayer == null && hd.PlayerControl))
					HumanPlayer = player;

				// Enforce each campaign house's authentic RA2/YR TechLevel (1..10) against [ObjectTechLevels]
				// from rules.ini/rulesmd.ini + map overrides (and BuildableInfo.TechLevel for external INI mods).
				player.PlayerActor?.TraitOrDefault<RA2CampaignTechOverrides>()
					?.ConfigureCampaignTechLevel(hd.TechLevel, data.ObjectTechLevels);

				// Apply exact 1.006 starting credits + Easy/Hard CampaignMoneyDelta
				var res = player.PlayerActor.TraitOrDefault<PlayerResources>();
				if (res != null)
				{
					var credits = hd.Credits;
					if (player == HumanPlayer)
					{
						if (Difficulty == CampaignDifficulty.Easy)
							credits += data.CampaignMoneyDeltaEasy;
						else if (Difficulty == CampaignDifficulty.Hard)
							credits += data.CampaignMoneyDeltaHard;
					}

					var delta = Math.Max(0, credits) - res.Cash;
					if (delta > 0)
						res.GiveCash(delta);
					else if (delta < 0)
						res.TakeCash(-delta);
				}
			}

			HumanPlayer ??= world.LocalPlayer ?? world.Players.FirstOrDefault(p => p.Playable);

			// Westwood campaign maps set MultiplayPassive=true or Civ*-style names on custom combat sub-houses
			// (e.g. yr-soviet-03 Civie3 owning Yuri's Grinder + Gattling Cannons, yr-allies-03 Backup1House/MSGuardHouse/PPTFHouse,
			// yr-soviet-01 Soviet2House, yr-allies-01 Special Apocalypse Tanks). Restore exact campaign.ini [House] Allies
			// diplomacy for active/armed combatant houses while keeping truly passive ambient/scenery houses mutually Neutral
			// so they never attack, never get auto-targeted, and never leak shroud vision to HumanPlayer.
			var combatTeamPlayers = CollectCombatTeamPlayers();
			var armedHostilePlayers = CollectArmedHostilePlayers(combatTeamPlayers);
			var passivePlayers = new HashSet<Player>();
			foreach (var p in world.Players)
			{
				if (p == HumanPlayer)
					continue;

				var hd = houseDataByPlayer.GetValueOrDefault(p);
				var hasCombatTeams = combatTeamPlayers.Contains(p);
				var isArmedHostile = armedHostilePlayers.Contains(p);
				var isTrulyPassive = !isArmedHostile && (IsPassiveHouseName(p.InternalName, hd?.Country) ||
					((p.NonCombatant || p.InternalName.Equals("Special", StringComparison.OrdinalIgnoreCase)) && !hasCombatTeams));

				if (isTrulyPassive)
					passivePlayers.Add(p);
			}

			foreach (var passive in passivePlayers)
			{
				foreach (var other in world.Players)
				{
					if (other == passive)
						continue;

					other.EnemyPlayersMask = other.EnemyPlayersMask.Except(passive.PlayerMask);
					other.AlliedPlayersMask = other.AlliedPlayersMask.Except(passive.PlayerMask);
					passive.EnemyPlayersMask = passive.EnemyPlayersMask.Except(other.PlayerMask);
					passive.AlliedPlayersMask = passive.AlliedPlayersMask.Except(other.PlayerMask);
				}
			}

			// Reconcile diplomacy for combatant houses that had NonCombatant=True in legacy map.yaml or are Special with combat teams.
			foreach (var p in world.Players)
			{
				if (p == HumanPlayer || passivePlayers.Contains(p))
					continue;
				if (!p.NonCombatant && !p.InternalName.Equals("Special", StringComparison.OrdinalIgnoreCase) && !armedHostilePlayers.Contains(p))
					continue;
				if (!houseDataByPlayer.TryGetValue(p, out var hd))
					continue;

				foreach (var other in world.Players)
				{
					if (other == p || passivePlayers.Contains(other))
						continue;
					if (!houseDataByPlayer.TryGetValue(other, out var ohd))
						continue;

					var allied = hd.Allies.Any(a => a.Equals(ohd.Name, StringComparison.OrdinalIgnoreCase) || a.Equals(ohd.Country, StringComparison.OrdinalIgnoreCase)) ||
						ohd.Allies.Any(a => a.Equals(hd.Name, StringComparison.OrdinalIgnoreCase) || a.Equals(hd.Country, StringComparison.OrdinalIgnoreCase));

					if (allied)
					{
						p.AlliedPlayersMask = p.AlliedPlayersMask.Union(other.PlayerMask);
						p.EnemyPlayersMask = p.EnemyPlayersMask.Except(other.PlayerMask);
						other.AlliedPlayersMask = other.AlliedPlayersMask.Union(p.PlayerMask);
						other.EnemyPlayersMask = other.EnemyPlayersMask.Except(p.PlayerMask);
					}
					else
					{
						p.EnemyPlayersMask = p.EnemyPlayersMask.Union(other.PlayerMask);
						p.AlliedPlayersMask = p.AlliedPlayersMask.Except(other.PlayerMask);
						other.EnemyPlayersMask = other.EnemyPlayersMask.Union(p.PlayerMask);
						other.AlliedPlayersMask = other.AlliedPlayersMask.Except(p.PlayerMask);
					}
				}

				// Clear legacy NonCombatant flag on hostile armed sub-houses (e.g. yr-soviet-03 Civie3, yr-allies-03 PPTFHouse)
				// so Ra2VehicleAutoTarget, RocketeerNativeTargets, and enemy stance colors engage them without requiring Ctrl force-fire.
				if (p.NonCombatant && armedHostilePlayers.Contains(p))
					p.OverrideNonCombatant(false);
			}

			// Classic RA2/YR enemy AI houses are never blinded by shroud (keep allied bots shrouded so HumanPlayer vision never leaks).
			foreach (var p in world.Players)
			{
				if (p == HumanPlayer || passivePlayers.Contains(p))
					continue;
				if (!p.IsBot && !combatTeamPlayers.Contains(p) && !armedHostilePlayers.Contains(p))
					continue;
				if (HumanPlayer != null && p.IsAlliedWith(HumanPlayer))
					continue;

				p.Shroud?.ExploreAll();
			}
		}

		public static bool TryResolveCampaignHouseColor(string colorName, out Color color)
		{
			color = default;
			if (string.IsNullOrWhiteSpace(colorName))
				return false;

			var hex = colorName.Trim().ToLowerInvariant() switch
			{
				"darkblue" or "blue" or "alliedload" or "darksky" => "2A62FF",
				"lightblue" => "64B4FF",
				"darkred" or "red" or "sovietload" => "FF1818",
				"gold" or "lightgold" or "yellow" => "FFD800",
				"green" => "00D000",
				"neongreen" => "00FF60",
				"darkgreen" => "009000",
				"orange" => "FF8400",
				"purple" or "purple2" or "purple3" or "yuriload" => "B430FF",
				"grey" or "lightgrey" => "C8C8C8",
				"white" => "FFFFFF",
				"teal" => "00E0D0",
				"neonblue" => "40D0FF",
				"magenta" => "FF40C0",
				_ => null
			};

			return hex != null && Color.TryParse(hex, out color);
		}

		public static bool IsPassiveHouseName(string houseName, string countryName)
		{
			if (string.IsNullOrWhiteSpace(houseName))
				return true;

			if (houseName.Contains("Army", StringComparison.OrdinalIgnoreCase))
				return false;

			if (houseName.Equals("Creeps", StringComparison.OrdinalIgnoreCase) ||
				houseName.Contains("Neutral", StringComparison.OrdinalIgnoreCase) ||
				houseName.Equals("PowerHouse", StringComparison.OrdinalIgnoreCase) ||
				houseName.Equals("BridgeHouse", StringComparison.OrdinalIgnoreCase) ||
				houseName.Contains("Civ", StringComparison.OrdinalIgnoreCase))
				return true;

			if (!string.IsNullOrWhiteSpace(countryName) &&
				(countryName.Contains("Neutral", StringComparison.OrdinalIgnoreCase) ||
				 (countryName.Contains("Civ", StringComparison.OrdinalIgnoreCase) && !countryName.Contains("Army", StringComparison.OrdinalIgnoreCase))))
				return true;

			return false;
		}

		HashSet<Player> CollectCombatTeamPlayers()
		{
			var result = new HashSet<Player>();
			if (data == null)
				return result;

			foreach (var tt in data.TeamTypes.Values)
			{
				var owner = ResolvePlayer(tt.House);
				if (owner == null || owner == HumanPlayer)
					continue;
				if (!data.TaskForces.TryGetValue(tt.TaskForceId, out var tf))
					continue;

				foreach (var entry in tf.Entries)
				{
					var t = entry.ActorType;
					if (string.IsNullOrEmpty(t))
						continue;
					if (t.StartsWith("civ", StringComparison.OrdinalIgnoreCase) ||
						t is "car" or "bus" or "taxi" or "ptruck" or "cop" or "cona" or "cblc" or "caml" or "cow" or "limo" or "euroc" or "jeep" or "stang" or "suvb" or "wini" or "dnoaa" or "dnob")
						continue;

					result.Add(owner);
					break;
				}
			}

			return result;
		}

		HashSet<Player> CollectArmedHostilePlayers(HashSet<Player> combatTeamPlayers)
		{
			var result = new HashSet<Player>();
			if (data == null || HumanPlayer == null)
				return result;

			var humanHd = houseDataByPlayer.GetValueOrDefault(HumanPlayer);

			bool IsAlliedInIni(CampaignHouseData a, CampaignHouseData b)
			{
				if (a == null || b == null)
					return false;

				return a.Allies.Any(x => x.Equals(b.Name, StringComparison.OrdinalIgnoreCase) || x.Equals(b.Country, StringComparison.OrdinalIgnoreCase)) ||
					b.Allies.Any(x => x.Equals(a.Name, StringComparison.OrdinalIgnoreCase) || x.Equals(a.Country, StringComparison.OrdinalIgnoreCase));
			}

			// Identify primary enemy combatant houses (non-passive and not allied with HumanPlayer).
			var primaryEnemyHouses = new List<CampaignHouseData>();
			foreach (var p in world.Players)
			{
				if (p == HumanPlayer)
					continue;
				if (!houseDataByPlayer.TryGetValue(p, out var phd))
					continue;
				if (IsPassiveHouseName(p.InternalName, phd.Country))
					continue;
				if (p.NonCombatant && !combatTeamPlayers.Contains(p))
					continue;
				if (IsAlliedInIni(phd, humanHd))
					continue;

				primaryEnemyHouses.Add(phd);
			}

			// Collect owners that hold placed armed combat units/defenses or key Yuri military structures (e.g. yagrnd/yapppt/yappet).
			var ownersWithPlacedWeapons = new HashSet<Player>();
			foreach (var a in world.Actors)
			{
				if (a.IsDead || !a.IsInWorld || a.Owner == null || a.Owner == HumanPlayer)
					continue;

				var name = a.Info.Name;
				if (a.Info.HasTraitInfo<AttackBaseInfo>() ||
					name.Equals("yagrnd", StringComparison.OrdinalIgnoreCase) ||
					name.Equals("yapppt", StringComparison.OrdinalIgnoreCase) ||
					name.Equals("yappet", StringComparison.OrdinalIgnoreCase))
					ownersWithPlacedWeapons.Add(a.Owner);
			}

			foreach (var p in ownersWithPlacedWeapons)
			{
				if (p.InternalName.Equals("Neutral", StringComparison.OrdinalIgnoreCase) ||
					p.InternalName.Equals("Creeps", StringComparison.OrdinalIgnoreCase))
					continue;
				if (!houseDataByPlayer.TryGetValue(p, out var hd))
					continue;
				if (IsAlliedInIni(hd, humanHd))
					continue;

				var namedPassive = IsPassiveHouseName(p.InternalName, hd.Country);
				var alliedWithEnemy = primaryEnemyHouses.Any(e => IsAlliedInIni(hd, e));

				// Promote armed houses unless they are purely passive civilian houses with no enemy-faction alliance.
				if (!namedPassive || alliedWithEnemy)
					result.Add(p);
			}

			return result;
		}

		void InitializeVariablesAndTriggers()
		{
			foreach (var kv in data.LocalVariables)
			{
				localVars[kv.Key] = kv.Value.Initial;
				localIntVars[kv.Key] = kv.Value.Initial ? 1 : 0;
			}

			foreach (var td in data.TriggerList)
			{
				var diffAllowed = IsDifficultyAllowed(td.EnabledEasy, td.EnabledNormal, td.EnabledHard);
				var initiallyEnabled = !td.InitiallyDisabled && diffAllowed;
				var rt = new TriggerRuntime(td, initiallyEnabled) { EnabledTick = 0 };
				triggers[td.Id] = rt;
				triggerOrder.Add(rt);
			}

			primaryTagByTriggerId.Clear();
			foreach (var tag in data.Tags.Values)
			{
				// Walk linked trigger chain attached to this Tag (:Spring)
				var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				var curId = tag.TriggerId;
				while (!string.IsNullOrEmpty(curId) && !curId.Equals("<none>", StringComparison.OrdinalIgnoreCase) &&
					visited.Add(curId) && triggers.TryGetValue(curId, out var tr))
				{
					if (!triggersByTag.TryGetValue(tag.Id, out var list))
					{
						list = new List<TriggerRuntime>();
						triggersByTag[tag.Id] = list;
					}

					if (!list.Contains(tr))
						list.Add(tr);

					primaryTagByTriggerId.TryAdd(tr.Data.Id, tag.Id);

					curId = tr.Data.LinkedTriggerId;
				}
			}

			// Pre-index CellTags attached to Event 25 (CrossedHLine) and Event 26 (CrossedVLine)
			// Verified RA2 1.006 FootClass::Per_Cell_Process.
			hLineCellTags.Clear();
			vLineCellTags.Clear();
			var seenH = new HashSet<(int, string)>();
			var seenV = new HashSet<(int, string)>();
			foreach (var kv in data.CellTags)
			{
				if (!triggersByTag.TryGetValue(kv.Value, out var trList))
					continue;

				var hasH = false;
				var hasV = false;
				foreach (var tr in trList)
				{
					foreach (var ev in tr.Data.Events)
					{
						if (ev.Type == 25) hasH = true;
						else if (ev.Type == 26) hasV = true;
					}
				}

				if (hasH && seenH.Add((kv.Key.Y, kv.Value)))
					hLineCellTags.Add((kv.Key.Y, kv.Value));
				if (hasV && seenV.Add((kv.Key.X, kv.Value)))
					vLineCellTags.Add((kv.Key.X, kv.Value));
			}
		}

		void BindPlacedActors()
		{
			// Match placed map actors by Map.ActorDefinitions key -> spawned Actor in world
			// OpenRA creates map actors in order; we match by type + location deterministically.
			var mapActorDefs = new Dictionary<string, (string Type, CPos Loc)>(StringComparer.OrdinalIgnoreCase);
			foreach (var node in world.Map.ActorDefinitions)
			{
				var ar = new ActorReference(node.Value.Value, node.Value.ToDictionary());
				var locInit = ar.GetOrDefault<LocationInit>();
				if (locInit != null)
					mapActorDefs[node.Key] = (ar.Type.ToLowerInvariant(), locInit.Value);
			}

			var usedActorIds = new HashSet<uint>();
			var matchedByKey = new Dictionary<string, Actor>(StringComparer.OrdinalIgnoreCase);

			Actor ResolvePlacedActor(string key)
			{
				if (matchedByKey.TryGetValue(key, out var existing))
					return existing;

				if (!mapActorDefs.TryGetValue(key, out var def))
					return null;

				var match = world.Actors.FirstOrDefault(a =>
					!a.IsDead &&
					a.IsInWorld &&
					!usedActorIds.Contains(a.ActorID) &&
					a.Info.Name.Equals(def.Type, StringComparison.OrdinalIgnoreCase) &&
					a.Location == def.Loc);

				if (match != null)
				{
					usedActorIds.Add(match.ActorID);
					matchedByKey[key] = match;
				}

				return match;
			}

			foreach (var kv in data.PlacedActorTags)
			{
				var match = ResolvePlacedActor(kv.Key);
				if (match != null)
					AttachTag(match, kv.Value);
			}

			// Record which AI houses started with a Construction Yard for BaseNode rebuild gating,
			// and snapshot starting buildings for Action 130 (RestoreStartingBuildings).
			housesStartedWithConYard.Clear();
			initialStartingBuildings.Clear();
			foreach (var a in world.Actors)
			{
				if (!a.IsDead && a.IsInWorld && a.Owner != null)
				{
					if (IsConstructionYardType(a.Info.Name))
						housesStartedWithConYard.Add(a.Owner);
					if (a.Info.HasTraitInfo<BuildingInfo>())
					{
						var lowerName = a.Info.Name.ToLowerInvariant();
						if (lowerName.EndsWith(".rubble", StringComparison.Ordinal))
						{
							var intactName = lowerName[..^".rubble".Length];
							if (world.Map.Rules.Actors.ContainsKey(intactName))
								initialStartingBuildings.Add((a.Owner, intactName, a.Location));
						}
						else if (a.Info.HasTraitInfo<IHealthInfo>())
						{
							initialStartingBuildings.Add((a.Owner, lowerName, a.Location));
						}
					}
				}
			}

			// Apply initial veterancy levels from PlacedActorVeterancy (Units/Infantry/Aircraft Veteran column).
			foreach (var kv in data.PlacedActorVeterancy)
			{
				var actor = ResolvePlacedActor(kv.Key);
				if (actor == null || actor.IsDead || !actor.IsInWorld || kv.Value <= 0)
					continue;

				var xp = actor.TraitOrDefault<GainsExperience>();
				if (xp != null && xp.CanGainLevel)
					xp.GiveLevels(kv.Value, silent: true);
			}

			// Apply initial mission stances/orders from PlacedActorMissions (Sleep, Harmless, Harvest, Hunt).
			foreach (var kv in data.PlacedActorMissions)
			{
				var actor = ResolvePlacedActor(kv.Key);
				if (actor == null || actor.IsDead || !actor.IsInWorld)
					continue;

				var mission = kv.Value.Trim();
				if (mission.Equals("Sleep", StringComparison.OrdinalIgnoreCase) ||
					mission.Equals("Harmless", StringComparison.OrdinalIgnoreCase))
				{
					if (actor.Owner != HumanPlayer)
						PutActorToSleep(actor);
				}
				else if (mission.Equals("Harvest", StringComparison.OrdinalIgnoreCase))
				{
					var harv = actor.TraitOrDefault<Harvester>();
					if (harv != null)
						actor.QueueActivity(false, new FindAndDeliverResources(actor));
				}
				else if (mission.Equals("Hunt", StringComparison.OrdinalIgnoreCase))
				{
					if (actor.Owner != HumanPlayer && actor.Info.HasTraitInfo<AttackBaseInfo>() && actor.Info.HasTraitInfo<IMoveInfo>())
						QueueSafeHunt(actor);
				}
			}

			StageOffMapScriptedActors();
		}

		public static Dictionary<string, string> BuildTriggerToTagMap(RA2CampaignData campaignData)
		{
			var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (campaignData == null)
				return map;

			foreach (var tag in campaignData.Tags.Values)
			{
				var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				var curId = tag.TriggerId;
				while (!string.IsNullOrEmpty(curId) && !curId.Equals("<none>", StringComparison.OrdinalIgnoreCase) &&
					visited.Add(curId) && campaignData.Triggers.TryGetValue(curId, out var td))
				{
					map.TryAdd(td.Id, tag.Id);
					curId = td.LinkedTriggerId;
				}
			}

			return map;
		}

		void PutActorToSleep(Actor actor)
		{
			if (actor == null || actor.IsDead)
				return;

			var autoTarget = actor.TraitOrDefault<AutoTarget>();
			if (autoTarget == null || sleepingActors.ContainsKey(actor.ActorID))
				return;

			sleepingActors[actor.ActorID] = autoTarget.Stance;
			autoTarget.SetStance(actor, UnitStance.HoldFire);
			actor.CancelActivity();
		}

		void WakeActor(Actor actor)
		{
			if (actor == null || !sleepingActors.Remove(actor.ActorID, out var savedStance))
				return;

			var autoTarget = actor.TraitOrDefault<AutoTarget>();
			if (autoTarget != null && autoTarget.Stance == UnitStance.HoldFire)
				autoTarget.SetStance(actor, savedStance != UnitStance.HoldFire ? savedStance : UnitStance.Defend);
		}

		HashSet<(Player Owner, string ActorType)> BuildAction4RecruitKeys()
		{
			var keys = new HashSet<(Player Owner, string ActorType)>();
			foreach (var td in data.TriggerList)
			{
				foreach (var act in td.Actions)
				{
					if (act.Type != 4 || string.IsNullOrEmpty(act.Param1Raw))
						continue;
					if (!data.TeamTypes.TryGetValue(act.Param1Raw, out var tt))
						continue;
					if (!data.TaskForces.TryGetValue(tt.TaskForceId, out var tf))
						continue;

					var owner = ResolvePlayer(tt.House);
					if (owner == null)
						continue;

					foreach (var entry in tf.Entries)
					{
						if (!string.IsNullOrEmpty(entry.ActorType))
							keys.Add((owner, entry.ActorType.ToLowerInvariant()));
					}
				}
			}

			return keys;
		}

		void StageOffMapScriptedActors()
		{
			var recruitKeys = BuildAction4RecruitKeys();
			var toStage = new List<Actor>();
			var strandedFriendly = new List<Actor>();

			foreach (var actor in world.Actors)
			{
				if (actor.IsDead || !actor.IsInWorld || !actor.Info.HasTraitInfo<MobileInfo>())
					continue;
				if (world.Map.ContainsPlayableCell(actor.Location))
					continue;

				var key = (actor.Owner, actor.Info.Name.ToLowerInvariant());
				if (recruitKeys.Contains(key))
					toStage.Add(actor);
				else if (HumanPlayer != null && !actor.Owner.NonCombatant &&
					(actor.Owner == HumanPlayer || actor.Owner.IsAlliedWith(HumanPlayer)))
					strandedFriendly.Add(actor);
			}

			var resetHumanShroud = false;
			foreach (var actor in toStage)
			{
				if (HumanPlayer != null && (actor.Owner == HumanPlayer || actor.Owner.IsAlliedWith(HumanPlayer)))
					resetHumanShroud = true;

				world.Remove(actor);
				stagedOffMapActors.Add(actor);
				actorCountsDirty = true;
			}

			if (resetHumanShroud)
				HumanPlayer?.Shroud.ResetExploration();

			if (strandedFriendly.Count > 0)
			{
				var usedEntryCells = new HashSet<CPos>();
				for (var i = 0; i < strandedFriendly.Count; i++)
				{
					var actor = strandedFriendly[i];
					var mobile = actor.TraitOrDefault<Mobile>();
					if (mobile == null)
						continue;

					var entry = FindNearestPlayableEntryCell(actor.Location, actor.Location, mobile, usedEntryCells);
					if (entry.HasValue)
						OrderActorMoveTo(actor, entry.Value, nearEnough: 0, columnIndex: i, reservedEntryCells: usedEntryCells);
				}
			}
		}

		public bool IsDifficultyAllowed(bool easy, bool normal, bool hard)
		{
			return Difficulty switch
			{
				CampaignDifficulty.Easy => easy,
				CampaignDifficulty.Normal => normal,
				CampaignDifficulty.Hard => hard,
				_ => normal
			};
		}

		// Exact 1.006 rules.ini [Easy]/[Normal]/[Difficult] difficulty multipliers:
		// Human receives selected difficulty; AI enemies receive mirrored difficulty (Easy<->Hard).
		int DifficultyTableIndex(Player owner)
		{
			if (owner == null || owner.NonCombatant || owner == HumanPlayer || (HumanPlayer != null && owner.IsAlliedWith(HumanPlayer)))
				return (int)Difficulty;

			return 2 - (int)Difficulty;
		}

		public int GetDamageModifierPercent(Player owner)
		{
			if (data == null || owner == null || owner.NonCombatant)
				return 100;

			var armor = data.DiffArmor[DifficultyTableIndex(owner)];
			if (armor <= 0.01f)
				return 100;

			// Higher Armor multiplier in RA2 means less incoming damage (1.2 -> 83%, 0.8 -> 125%).
			return Math.Clamp((int)Math.Round(100f / armor), 10, 500);
		}

		public int GetReloadModifierPercent(Player owner)
		{
			if (data == null || owner == null || owner.NonCombatant)
				return 100;

			var rof = data.DiffRof[DifficultyTableIndex(owner)];
			return Math.Clamp((int)Math.Round(100f * rof), 10, 500);
		}

		public int GetBuildTimeModifierPercent(Player owner)
		{
			if (data == null || owner == null || owner.NonCombatant)
				return 100;

			var bt = data.DiffBuildTime[DifficultyTableIndex(owner)];
			return Math.Clamp((int)Math.Round(100f * bt), 10, 500);
		}

		public int GetFirepowerModifierPercent(Player owner)
		{
			if (data == null || owner == null || owner.NonCombatant)
				return 100;

			var fp = data.DiffFirepower[DifficultyTableIndex(owner)];
			return Math.Clamp((int)Math.Round(100f * fp), 10, 500);
		}

		public int GetSpeedModifierPercent(Player owner, bool isAircraft)
		{
			if (data == null || owner == null || owner.NonCombatant)
				return 100;

			var sp = isAircraft
				? data.DiffAirSpeed[DifficultyTableIndex(owner)]
				: data.DiffGroundSpeed[DifficultyTableIndex(owner)];
			return Math.Clamp((int)Math.Round(100f * sp), 10, 500);
		}

		public int GetCostModifierPercent(Player owner)
		{
			if (data == null || owner == null || owner.NonCombatant)
				return 100;

			var cost = data.DiffCost[DifficultyTableIndex(owner)];
			return Math.Clamp((int)Math.Round(100f * cost), 10, 500);
		}

		public bool HasTag(Actor actor) => actor != null && actorTags.ContainsKey(actor.ActorID);

		public void AttachTag(Actor actor, string tagId)
		{
			if (actor == null || string.IsNullOrEmpty(tagId) || tagId.Equals("None", StringComparison.OrdinalIgnoreCase))
				return;

			if (actorTags.TryGetValue(actor.ActorID, out var oldTag) && actorsByTag.TryGetValue(oldTag, out var oldSet))
				oldSet.Remove(actor.ActorID);

			actorTags[actor.ActorID] = tagId;
			if (!actorsByTag.TryGetValue(tagId, out var set))
			{
				set = new HashSet<uint>();
				actorsByTag[tagId] = set;
			}

			set.Add(actor.ActorID);
		}

		Player ResolvePlayer(string houseOrCountry)
		{
			if (string.IsNullOrWhiteSpace(houseOrCountry))
				return null;

			var k = houseOrCountry.Trim();
			if (playersByHouseName.TryGetValue(k, out var p))
				return p;
			if (playersByCountry.TryGetValue(k, out p))
				return p;
			if (int.TryParse(k, out var idx) && playersByHouseIndex.TryGetValue(idx, out p))
				return p;

			var hd = data?.ResolveHouse(k);
			if (hd != null && playersByHouseIndex.TryGetValue(hd.Index, out p))
				return p;

			return null;
		}

		Player ResolvePlayerByIndex(int index)
		{
			if (playersByHouseIndex.TryGetValue(index, out var p))
				return p;

			return null;
		}

		public void InvalidateActorCounts()
		{
			actorCountsDirty = true;
		}

		public void NotifyActorRemoved(Actor actor)
		{
			if (!initialized || actor == null)
				return;

			pendingAddedActors.Remove(actor);
			actorCountsDirty = true;
		}

		public void NotifyActorAdded(Actor actor)
		{
			if (!initialized || actor == null)
				return;

			pendingAddedActors.Remove(actor);
			actorCountsDirty = true;

			if (!actor.Info.HasTraitInfo<BuildingInfo>())
				return;

			// Event 19: BuildBuildingType (fires when a house places/completes a building)
			if (currentTick <= 1)
				return;

			var owner = actor.Owner;
			var type = actor.Info.Name.ToLowerInvariant();
			foreach (var tr in triggerOrder)
			{
				if (!tr.Enabled || tr.Destroyed)
					continue;

				var trigOwner = ResolvePlayer(tr.Data.House);
				if (trigOwner != null && trigOwner != owner)
					continue;

				for (var i = 0; i < tr.Data.Events.Count; i++)
				{
					var ev = tr.Data.Events[i];
					if (ev.Type == 19 && data.BuildingTypeByIndex.TryGetValue(ev.Param2Int, out var bType) && bType == type)
						tr.EventLatched[i] = true;
				}
			}
		}

		public void NotifyActorKilled(Actor actor, Actor attacker)
		{
			if (!initialized || actor == null)
				return;

			pendingOwnerChanges.Remove(actor.ActorID);
			pendingAddedActors.Remove(actor);
			actorCountsDirty = true;
			sleepingActors.Remove(actor.ActorID);

			if (actor.Owner != null)
			{
				if (actor.Info.HasTraitInfo<BuildingInfo>() && actor.Info.HasTraitInfo<IHealthInfo>())
					houseBuildingsDestroyed[actor.Owner] = houseBuildingsDestroyed.GetValueOrDefault(actor.Owner) + 1;
				else if ((actor.Info.HasTraitInfo<MobileInfo>() || actor.Info.HasTraitInfo<AircraftInfo>()) && actor.Info.HasTraitInfo<IHealthInfo>())
					houseUnitsDestroyed[actor.Owner] = houseUnitsDestroyed.GetValueOrDefault(actor.Owner) + 1;
			}

			if (actorTags.TryGetValue(actor.ActorID, out var tagId))
			{
				if (data.Tags.TryGetValue(tagId, out var tag))
				{
					var allDead = true;
					if (tag.RepeatMode == 1 && actorsByTag.TryGetValue(tagId, out var set))
					{
						foreach (var id in set)
						{
							if (id == actor.ActorID)
								continue;

							var other = world.Actors.FirstOrDefault(a => a.ActorID == id && !a.IsDead && a.IsInWorld)
								?? stagedOffMapActors.FirstOrDefault(a => a.ActorID == id && !a.IsDead);
							if (other != null)
							{
								allDead = false;
								break;
							}
						}
					}

					if (allDead)
					{
						// Event 7 (DestroyedByPlayer), Event 29 (DestroyedByAnybody), Event 48 (DestroyedByAnything)
						if (attacker != null && attacker.Owner == HumanPlayer)
							SpringTagEvent(tagId, 7, actor);
						SpringTagEvent(tagId, 29, actor);
						SpringTagEvent(tagId, 48, actor);
					}
				}

				if (actorsByTag.TryGetValue(tagId, out var s))
					s.Remove(actor.ActorID);
				actorTags.Remove(actor.ActorID);
			}

			// Event 31 (BridgeDestroyed, covers both ground-level and elevated BridgeHut bridges)
			if (data.CellTags.Count > 0 &&
				(actor.Info.Name.StartsWith("lobrd", StringComparison.OrdinalIgnoreCase) ||
				actor.Info.Name.StartsWith("bridge", StringComparison.OrdinalIgnoreCase) ||
				actor.Info.Name.StartsWith("elev", StringComparison.OrdinalIgnoreCase) ||
				actor.Info.Name.Equals("cabhut", StringComparison.OrdinalIgnoreCase) ||
				actor.Info.HasTraitInfo<BridgeHutInfo>()))
			{
				var loc = actor.Location;
				foreach (var kv in data.CellTags)
				{
					if ((kv.Key - loc).LengthSquared <= 36)
						SpringTagEvent(kv.Value, 31, actor);
				}
			}
		}

		public void NotifyActorLeftMap(Actor actor)
		{
			if (!initialized || actor == null)
				return;

			actorCountsDirty = true;
			lastActorCellForCellTags.Remove(actor.ActorID);

			var lower = actor.Info.Name.ToLowerInvariant();
			if (lower.StartsWith("civ", StringComparison.Ordinal) || lower is "pres" or "eins" or "rmnv" or "ctech")
				civiliansEvacuatedCount++;

			if (actorTags.TryGetValue(actor.ActorID, out var tagId))
				SpringTagEvent(tagId, 23, actor);
		}

		public void NotifyCratePickedUp(Actor collector, Actor crate)
		{
			if (!initialized || collector == null)
				return;

			anyCratePickedUp = true;
			if (crate != null && actorTags.TryGetValue(crate.ActorID, out var crateTag))
			{
				SpringTagEvent(crateTag, 49, collector);
				SpringTagEvent(crateTag, 50, collector);
			}
		}

		public void NotifyActorDamaged(Actor actor, Actor attacker)
		{
			if (!initialized || actor == null)
				return;

			WakeActor(actor);

			if (actorTags.TryGetValue(actor.ActorID, out var tagId))
			{
				SpringTagEvent(tagId, 6, actor);

				var attackerHouseIdx = -1;
				if (attacker != null && attacker.Owner != null && houseDataByPlayer.TryGetValue(attacker.Owner, out var ahd))
					attackerHouseIdx = ahd.Index;
				if (attacker != null && attacker != world.WorldActor && attacker != actor)
					SpringTagEvent(tagId, 38, actor, attackerHouseIdx); // Event 38: FirstDamagedCombatOnly
				SpringTagEvent(tagId, 41, actor, attackerHouseIdx); // Event 41: FirstDamagedAnySource
				if (attackerHouseIdx >= 0)
					SpringTagEvent(tagId, 44, actor, attackerHouseIdx); // Event 44: AttackedByHouse

				var health = actor.TraitOrDefault<IHealth>();
				if (health != null && health.MaxHP > 0)
				{
					if (health.HP * 2 <= health.MaxHP)
					{
						SpringTagEvent(tagId, 39, actor); // Yellow / Half health
						SpringTagEvent(tagId, 42, actor); // HalfHealthAnySource
					}

					if (health.HP * 4 <= health.MaxHP)
					{
						SpringTagEvent(tagId, 40, actor); // Red / Quarter health
						SpringTagEvent(tagId, 43, actor); // YR QuarterHealth (<= 25%)
					}
				}
			}
		}

		public void NotifyActorDiscovered(Actor actor, Player discoverer)
		{
			if (!initialized || actor == null || discoverer != HumanPlayer)
				return;

			if (actor.Owner != null)
				discoveredHouses.Add(actor.Owner);

			if (actorTags.TryGetValue(actor.ActorID, out var tagId))
				SpringTagEvent(tagId, 4, actor);
		}

		public void NotifyActorInfiltrated(Actor actor, Actor infiltrator)
		{
			if (!initialized || actor == null)
				return;

			if (actorTags.TryGetValue(actor.ActorID, out var tagId))
			{
				var idx = -1;
				if (infiltrator?.Owner != null && houseDataByPlayer.TryGetValue(infiltrator.Owner, out var ihd))
					idx = ihd.Index;
				SpringTagEvent(tagId, 2, actor, idx); // Event 2: SpiedBy
				SpringTagEvent(tagId, 3, actor, idx); // Event 3: ThievedBy
				SpringTagEvent(tagId, 53, actor, idx); // Event 53: SpyAsHouse
				SpringTagEvent(tagId, 54, actor, idx); // Event 54: SpyAsInfantry
			}
		}

		public void NotifyUnitProduced(Actor producer, Actor produced)
		{
			if (!initialized || produced == null)
				return;

			var owner = produced.Owner;
			var type = produced.Info.Name.ToLowerInvariant();

			foreach (var tr in triggerOrder)
			{
				if (!tr.Enabled || tr.Destroyed)
					continue;

				var trigOwner = ResolvePlayer(tr.Data.House);
				if (trigOwner != null && trigOwner != owner)
					continue;

				for (var i = 0; i < tr.Data.Events.Count; i++)
				{
					var ev = tr.Data.Events[i];
					if (ev.Type == 20 && data.VehicleTypeByIndex.TryGetValue(ev.Param2Int, out var vType) && vType == type)
						tr.EventLatched[i] = true;
					else if (ev.Type == 21 && data.InfantryTypeByIndex.TryGetValue(ev.Param2Int, out var iType) && iType == type)
						tr.EventLatched[i] = true;
					else if (ev.Type == 22 && data.AircraftTypeByIndex.TryGetValue(ev.Param2Int, out var aType) && aType == type)
						tr.EventLatched[i] = true;
				}
			}
		}

		public void NotifyOwnerChanged(Actor actor, Player oldOwner, Player newOwner)
		{
			if (!initialized || actor == null || oldOwner == newOwner || newOwner == null)
				return;

			pendingOwnerChanges.Remove(actor.ActorID);
			actorCountsDirty = true;

			if (actorTags.TryGetValue(actor.ActorID, out var tagId) &&
				houseDataByPlayer.TryGetValue(newOwner, out var nhd))
			{
				// Engineer building capture springs Event 1 (EnteredBy) in RA2/YR (e.g. yr-allies-01 PP1_Entered..PP8_Entered)
				// without tripping Event 44 (AttackedByHouse) warnings on the same tag.
				// Mind Control / capture on non-buildings keeps Event 44 (e.g. soviet-09 President captured by Yuri).
				if (actor.Info.HasTraitInfo<BuildingInfo>())
					SpringTagEvent(tagId, 1, actor, nhd.Index);
				else
					SpringTagEvent(tagId, 44, actor, nhd.Index);
			}
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (!initialized)
				return;

			if (order.OrderString == "RA2CampaignSelect")
			{
				var subject = order.Subject;
				if (subject == null || subject.IsDead)
					return;

				if (actorTags.TryGetValue(subject.ActorID, out var tagId))
					SpringTagEvent(tagId, 33, subject);
				return;
			}
		}
	}
}
