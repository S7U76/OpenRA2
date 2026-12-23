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
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Mods;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.AI
{
	[TraitLocation(SystemActors.Player)]
	[Desc("Foundation context module for native Red Alert 2 / Yuri's Revenge Skirmish AI (Easy, Medium, Brutal). " +
		"Loads cached rules.ini/ai.ini (or rulesmd.ini/aimd.ini) datasets and resolves player difficulty and side index.")]
	public sealed class RA2SkirmishAiModuleInfo : ConditionalTraitInfo
	{
		public override object Create(ActorInitializer init) => new RA2SkirmishAiModule(init.Self, this);
	}

	public sealed class RA2SkirmishAiModule : ConditionalTrait<RA2SkirmishAiModuleInfo>, IBotEnabled, IBotTick, IBotRespondToAttack
	{
		readonly World world;

		public World World => world;
		public RA2AiDifficulty Difficulty { get; private set; } = RA2AiDifficulty.Medium;
		public RA2SkirmishAiDataset Dataset { get; private set; }
		public RA2BaseBuilder BaseBuilder { get; private set; }
		public RA2TeamManager TeamManager { get; private set; }
		public RA2ScriptRunner ScriptRunner { get; private set; }
		public RA2TacticsManager TacticsManager { get; private set; }
		public RA2UltimateController UltimateController { get; private set; }
		public int SideIndex { get; private set; } = 1; // 1 = Allies, 2 = Soviets, 3 = Yuri, 4+ custom
		public bool IsInitialized { get; private set; }

		public RA2SkirmishAiModule(Actor self, RA2SkirmishAiModuleInfo info)
			: base(info)
		{
			world = self.World;
		}

		void IBotEnabled.BotEnabled(IBot bot)
		{
			if (RA2AiDifficultyExts.TryFromBotType(bot.Info.Type, out var diff))
				Difficulty = diff;

			Dataset = RA2SkirmishAiDataLoader.Load(Game.ModData);
			SideIndex = ResolveAiSideIndex(bot.Player);
			BaseBuilder = new RA2BaseBuilder(world, bot.Player, this);
			TeamManager = new RA2TeamManager(world, bot.Player, this);
			ScriptRunner = new RA2ScriptRunner(world, bot.Player, this);
			TacticsManager = new RA2TacticsManager(world, bot.Player, this);
			if (Difficulty.IsUltimate())
				UltimateController = new RA2UltimateController(world, bot.Player, this);
			IsInitialized = true;
		}

		void IBotTick.BotTick(IBot bot)
		{
			if (!IsInitialized)
				return;

			BaseBuilder?.Tick(bot);
			TeamManager?.Tick(bot);
			ScriptRunner?.Tick(bot);
			TacticsManager?.Tick(bot);
			UltimateController?.Tick(bot);
		}

		void IBotRespondToAttack.RespondToAttack(IBot bot, Actor self, AttackInfo e)
		{
			if (!IsInitialized)
				return;

			BaseBuilder?.RespondToAttack(bot, self, e);
			ScriptRunner?.RespondToAttack(bot, self, e);
		}

		public static int ResolveAiSideIndex(Player player)
		{
			var faction = player?.Faction?.InternalName;
			if (string.IsNullOrEmpty(faction))
				return 1;

			if (RA2SideRegistry.TryGetCountry(faction, out var country))
				return RA2SideRegistry.GetSideIndex(country.SideId) + 1;

			return faction.ToLowerInvariant() switch
			{
				"america" or "germany" or "england" or "france" or "korea" => 1,
				"cuba" or "libya" or "iraq" or "russia" => 2,
				"yuri" => 3,
				_ => 1
			};
		}
	}
}
