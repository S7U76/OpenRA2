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
using System.IO;
using System.Text.Json;

namespace OpenRA.Mods.RA2.Campaign
{
	/// <summary>
	/// Persists campaign mission unlock state and completed difficulty records per mod.
	/// </summary>
	public sealed class RA2CampaignProgress
	{
		static readonly JsonSerializerOptions JsonOptions = new()
		{
			WriteIndented = true,
			PropertyNameCaseInsensitive = true
		};

		sealed class ProgressFileModel
		{
			public bool UnlockAllForTest { get; set; }
			public Dictionary<string, List<string>> UnlockedMissions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
			public Dictionary<string, Dictionary<string, string>> CompletedMissions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
		}

		readonly string filePath;
		ProgressFileModel model = new();

		public bool UnlockAllForTest
		{
			get => model.UnlockAllForTest;
			set => model.UnlockAllForTest = value;
		}

		public static string DefaultFilePath => Path.Combine(Platform.SupportDir, "campaign-progress.json");

		public RA2CampaignProgress(string filePath = null)
		{
			this.filePath = string.IsNullOrWhiteSpace(filePath) ? DefaultFilePath : filePath;
			Load();
		}

		public static RA2CampaignProgress LoadDefault() => new(DefaultFilePath);

		public static void RecordMissionVictoryGlobal(string modId, string missionId, string nextMissionId, string difficultyId)
		{
			var progress = LoadDefault();
			progress.RecordMissionVictory(modId, missionId, nextMissionId, difficultyId);
			progress.Save();
		}

		public void Load()
		{
			try
			{
				if (!File.Exists(filePath))
				{
					model = new ProgressFileModel();
					return;
				}

				var json = File.ReadAllText(filePath);
				var parsed = JsonSerializer.Deserialize<ProgressFileModel>(json, JsonOptions);
				model = NormalizeModel(parsed);
			}
			catch
			{
				model = new ProgressFileModel();
			}
		}

		public void Save()
		{
			try
			{
				var dir = Path.GetDirectoryName(filePath);
				if (!string.IsNullOrEmpty(dir))
					Directory.CreateDirectory(dir);

				var json = JsonSerializer.Serialize(model, JsonOptions);
				File.WriteAllText(filePath, json);
			}
			catch
			{
				// Ignore filesystem write errors in read-only or sandboxed environments.
			}
		}

		public bool IsMissionUnlocked(string modId, IReadOnlyList<string> orderedMissionIds, int index)
		{
			if (orderedMissionIds == null || index < 0 || index >= orderedMissionIds.Count)
				return false;

			if (model.UnlockAllForTest || index == 0)
				return true;

			var modKey = NormalizeKey(modId);
			var missionId = NormalizeKey(orderedMissionIds[index]);
			if (IsExplicitlyUnlocked(modKey, missionId) || GetCompletedDifficulty(modKey, missionId) != null)
				return true;

			var prevId = NormalizeKey(orderedMissionIds[index - 1]);
			return GetCompletedDifficulty(modKey, prevId) != null;
		}

		public string GetCompletedDifficulty(string modId, string missionId)
		{
			var modKey = NormalizeKey(modId);
			var key = NormalizeKey(missionId);
			if (string.IsNullOrEmpty(modKey) || string.IsNullOrEmpty(key))
				return null;

			if (model.CompletedMissions.TryGetValue(modKey, out var completed) &&
				completed.TryGetValue(key, out var diff) &&
				!string.IsNullOrWhiteSpace(diff))
				return diff;

			return null;
		}

		public int GetDefaultSelectedIndex(string modId, IReadOnlyList<string> orderedMissionIds)
		{
			if (orderedMissionIds == null || orderedMissionIds.Count == 0)
				return 0;

			if (model.UnlockAllForTest)
				return 0;

			var highestUnlocked = 0;
			for (var i = 0; i < orderedMissionIds.Count; i++)
			{
				if (IsMissionUnlocked(modId, orderedMissionIds, i))
					highestUnlocked = i;
			}

			return highestUnlocked;
		}

		public void RecordMissionVictory(string modId, string missionId, string nextMissionId, string difficultyId)
		{
			var modKey = NormalizeKey(modId);
			var key = NormalizeKey(missionId);
			if (string.IsNullOrEmpty(modKey) || string.IsNullOrEmpty(key))
				return;

			var normalizedDiff = NormalizeDifficulty(difficultyId);
			if (!model.CompletedMissions.TryGetValue(modKey, out var completed))
			{
				completed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
				model.CompletedMissions[modKey] = completed;
			}

			if (!completed.TryGetValue(key, out var existing) || DifficultyRank(normalizedDiff) >= DifficultyRank(existing))
				completed[key] = normalizedDiff;

			AddUnlocked(modKey, key);

			var nextKey = NormalizeKey(nextMissionId);
			if (!string.IsNullOrEmpty(nextKey))
				AddUnlocked(modKey, nextKey);
		}

		bool IsExplicitlyUnlocked(string modKey, string missionKey)
		{
			if (!model.UnlockedMissions.TryGetValue(modKey, out var list))
				return false;

			foreach (var item in list)
				if (string.Equals(item, missionKey, StringComparison.OrdinalIgnoreCase))
					return true;

			return false;
		}

		void AddUnlocked(string modKey, string missionKey)
		{
			if (!model.UnlockedMissions.TryGetValue(modKey, out var list))
			{
				list = new List<string>();
				model.UnlockedMissions[modKey] = list;
			}

			foreach (var item in list)
				if (string.Equals(item, missionKey, StringComparison.OrdinalIgnoreCase))
					return;

			list.Add(missionKey);
		}

		static ProgressFileModel NormalizeModel(ProgressFileModel parsed)
		{
			var normalized = new ProgressFileModel
			{
				UnlockAllForTest = parsed?.UnlockAllForTest ?? false
			};

			if (parsed?.UnlockedMissions != null)
			{
				foreach (var kv in parsed.UnlockedMissions)
				{
					var modKey = NormalizeKey(kv.Key);
					if (string.IsNullOrEmpty(modKey) || kv.Value == null)
						continue;

					var dedup = new List<string>();
					var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
					foreach (var entry in kv.Value)
					{
						var m = NormalizeKey(entry);
						if (!string.IsNullOrEmpty(m) && seen.Add(m))
							dedup.Add(m);
					}

					normalized.UnlockedMissions[modKey] = dedup;
				}
			}

			if (parsed?.CompletedMissions != null)
			{
				foreach (var kv in parsed.CompletedMissions)
				{
					var modKey = NormalizeKey(kv.Key);
					if (string.IsNullOrEmpty(modKey) || kv.Value == null)
						continue;

					var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
					foreach (var entry in kv.Value)
					{
						var m = NormalizeKey(entry.Key);
						if (!string.IsNullOrEmpty(m))
							map[m] = NormalizeDifficulty(entry.Value);
					}

					normalized.CompletedMissions[modKey] = map;
				}
			}

			return normalized;
		}

		static string NormalizeKey(string value)
		{
			if (string.IsNullOrWhiteSpace(value))
				return "";

			return Path.GetFileNameWithoutExtension(value.Trim()).ToLowerInvariant();
		}

		static string NormalizeDifficulty(string difficultyId)
		{
			if (string.IsNullOrWhiteSpace(difficultyId))
				return "normal";

			return difficultyId.Trim().ToLowerInvariant() switch
			{
				"easy" => "easy",
				"hard" or "harder" => "hard",
				_ => "normal"
			};
		}

		static int DifficultyRank(string difficultyId) => NormalizeDifficulty(difficultyId) switch
		{
			"easy" => 1,
			"hard" => 3,
			_ => 2
		};
	}
}
