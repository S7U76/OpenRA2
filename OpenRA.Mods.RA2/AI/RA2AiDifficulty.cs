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

namespace OpenRA.Mods.RA2.AI
{
	/// <summary>
	/// Original Red Alert 2 / Yuri's Revenge Skirmish AI difficulty index.
	/// Matches rules.ini / rulesmd.ini 3-value array order: [0] = Brutal (Hard), [1] = Medium, [2] = Easy.
	/// Ultimate (3) is the custom Ultimate OpenRA2 AI that uses Brutal rules indices plus pro-level strategy.
	/// </summary>
	public enum RA2AiDifficulty
	{
		Brutal = 0,
		Medium = 1,
		Easy = 2,
		Ultimate = 3
	}

	public static class RA2AiDifficultyExts
	{
		public const string EasyBotType = "ra2_easy";
		public const string MediumBotType = "ra2_medium";
		public const string BrutalBotType = "ra2_brutal";
		public const string UltimateBotType = "ra2_ultimate";

		public static bool IsUltimate(this RA2AiDifficulty difficulty) => difficulty == RA2AiDifficulty.Ultimate;

		public static int ToRulesIndex(this RA2AiDifficulty difficulty) =>
			difficulty == RA2AiDifficulty.Ultimate ? 0 : (int)difficulty;

		public static bool TryFromBotType(string botType, out RA2AiDifficulty difficulty)
		{
			if (string.Equals(botType, EasyBotType, StringComparison.OrdinalIgnoreCase))
			{
				difficulty = RA2AiDifficulty.Easy;
				return true;
			}

			if (string.Equals(botType, MediumBotType, StringComparison.OrdinalIgnoreCase))
			{
				difficulty = RA2AiDifficulty.Medium;
				return true;
			}

			if (string.Equals(botType, BrutalBotType, StringComparison.OrdinalIgnoreCase))
			{
				difficulty = RA2AiDifficulty.Brutal;
				return true;
			}

			if (string.Equals(botType, UltimateBotType, StringComparison.OrdinalIgnoreCase))
			{
				difficulty = RA2AiDifficulty.Ultimate;
				return true;
			}

			difficulty = RA2AiDifficulty.Medium;
			return false;
		}

		public static T Select<T>(this RA2AiDifficulty difficulty, T[] values, T fallback)
		{
			if (values == null || values.Length == 0)
				return fallback;

			var idx = difficulty.ToRulesIndex();
			if (idx >= 0 && idx < values.Length)
				return values[idx];

			return values[^1];
		}
	}
}
