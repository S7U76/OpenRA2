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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Primitives;

namespace OpenRA.Mods.RA2.Campaign
{
	public enum CampaignDifficulty
	{
		Easy = 0,
		Normal = 1,
		Hard = 2
	}

	public sealed class CampaignBaseNodeData
	{
		public string ActorType;
		public CPos Cell;
	}

	public sealed class CampaignHouseData
	{
		public int Index; // 13+ for map houses (after rules.ini [Countries] 0..12)
		public string Name;
		public string OpenRAPlayerName;
		public string Country;
		public string Color;
		public int TechLevel = 10;
		public int Credits;
		public string Edge;
		public bool PlayerControl;
		public string[] Allies = Array.Empty<string>();
		public readonly List<CampaignBaseNodeData> BaseNodes = new();
	}

	public sealed class CampaignTagData
	{
		public string Id;
		public int RepeatMode; // 0 = one-shot, 1 = AND all attached, 2 = repeating
		public string Name;
		public string TriggerId;
	}

	public sealed class CampaignEventData
	{
		public int Type;
		public int Param1;
		public string Param2Raw;
		public int Param2Int;
		public string Param3Raw;
	}

	public sealed class CampaignActionData
	{
		public int Type;
		public int ParamType;
		public string Param1Raw;
		public int Param1Int;
		public int Param2;
		public int Param3;
		public int Param4;
		public int Param5;
		public string WaypointRaw;
		public int WaypointIndex; // -1 if not a valid waypoint
	}

	public sealed class CampaignTriggerData
	{
		public string Id;
		public string House;
		public string LinkedTriggerId;
		public string Name;
		public bool InitiallyDisabled;
		public bool EnabledEasy;
		public bool EnabledNormal;
		public bool EnabledHard;
		public readonly List<CampaignEventData> Events = new();
		public readonly List<CampaignActionData> Actions = new();
	}

	public sealed class CampaignTaskForceEntry
	{
		public int Count;
		public string ActorType; // lowercase OpenRA actor type
		public string RawType;
	}

	public sealed class CampaignTaskForceData
	{
		public string Id;
		public string Name;
		public int Group = -1;
		public readonly List<CampaignTaskForceEntry> Entries = new();
	}

	public sealed class CampaignScriptStep
	{
		public int Action;
		public int Argument;
	}

	public sealed class CampaignScriptData
	{
		public string Id;
		public string Name;
		public readonly List<CampaignScriptStep> Steps = new();
	}

	public sealed class CampaignTeamTypeData
	{
		public string Id;
		public string Name;
		public string House;
		public string TaskForceId;
		public string ScriptId;
		public int WaypointIndex = -1;
		public int TransportWaypointIndex = -1;
		public string TagId;
		public bool Full;
		public bool Droppod;
		public bool UseTransportOrigin;
		public bool Whiner;
		public bool Autocreate;
		public bool Prebuilt;
		public bool Reinforce;
		public bool OnTransOnly;
		public bool Aggressive;
		public bool OnlyTargetHouseEnemy;
		public bool Recruiter;
		public bool AreTeamMembersRecruitable;
		public int Max = 5;
		public int Priority = 5;
	}

	public sealed class CampaignAITriggerData
	{
		public string Id;
		public string Name;
		public string Team1Id;
		public string Team2Id;
		public string OwnerHouse;
		public int TechLevel;
		public int ConditionType; // -1=pool, 0=enemy owns, 1=owner owns, 2=enemy yellow power, 3=enemy red power, 4=enemy money>=N
		public string ConditionObject; // lowercase OpenRA actor type (e.g. nahand)
		public int ComparatorOp; // 0:<, 1:<=, 2:==, 3:>=, 4:>, 5:!=
		public int ComparatorCount;
		public float Weight;
		public float MinWeight;
		public float MaxWeight;
		public int Side; // 0=All, 1=Allies, 2=Soviets, 3=Yuri
		public bool Enabled;
		public bool Easy;
		public bool Normal;
		public bool Hard;
	}

	public sealed class CampaignSoundEntry
	{
		public string Key;
		public string[] Files = Array.Empty<string>();
		public bool IsLoop;
		public bool IsAmbient;
		public int Volume = 100;
	}
}
