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
using OpenRA.FileSystem;
using OpenRA.Mods.RA2.FileFormats.Mpr;

namespace OpenRA.Mods.RA2.Mods
{
	public sealed class RA2SoundEntry
	{
		public string Id { get; set; }
		public List<string> Sounds { get; } = new();
		public int Volume { get; set; } = 100;
		public string Control { get; set; }
	}

	public sealed class RA2VoiceCompileRequest
	{
		public string VoiceSetName { get; init; }
		public bool IsInfantry { get; init; }
		public string VoiceSelect { get; init; }
		public string VoiceMove { get; init; }
		public string VoiceAttack { get; init; }
		public string VoiceFeedback { get; init; }
		public string VoiceSpecialAttack { get; init; }
		public string VoiceHarvest { get; init; }
		public string DieSound { get; init; }
	}

	public sealed class RA2CompiledAudioResult
	{
		public IReadOnlyList<MiniYamlNode> VoiceNodes { get; init; }
		public IReadOnlyList<MiniYamlNode> NotificationNodes { get; init; }
	}

	/// <summary>
	/// Dynamic compiler for sound.ini / soundmd.ini / soundmo.ini generating OpenRA Voices and Notifications YAML.
	/// </summary>
	public sealed class RA2SoundIniIndex
	{
		readonly Dictionary<string, RA2SoundEntry> entries = new(StringComparer.OrdinalIgnoreCase);

		public int EntryCount => entries.Count;

		public static RA2SoundIniIndex Parse(IEnumerable<MprIniDocument> soundDocs)
		{
			var index = new RA2SoundIniIndex();
			if (soundDocs == null)
				return index;

			foreach (var doc in soundDocs)
			{
				if (doc == null)
					continue;

				foreach (var sec in doc.Sections)
				{
					if (sec.Entries.Count == 0 || string.IsNullOrWhiteSpace(sec.Name)
						|| sec.Name.Equals("SoundList", StringComparison.OrdinalIgnoreCase))
						continue;

					var rawSounds = sec.GetValueOrDefault("Sounds");
					if (string.IsNullOrWhiteSpace(rawSounds) && !index.entries.ContainsKey(sec.Name))
						continue;

					if (!index.entries.TryGetValue(sec.Name, out var entry))
					{
						entry = new RA2SoundEntry { Id = sec.Name };
						index.entries[sec.Name] = entry;
					}

					if (!string.IsNullOrWhiteSpace(rawSounds))
					{
						entry.Sounds.Clear();
						foreach (var token in rawSounds.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries))
						{
							var clean = CleanSoundToken(token);
							if (!string.IsNullOrEmpty(clean))
								entry.Sounds.Add(clean);
						}
					}

					var vol = sec.GetValueOrDefault("Volume");
					if (!string.IsNullOrWhiteSpace(vol) && int.TryParse(vol.Trim(), out var v))
						entry.Volume = Math.Clamp(v, 0, 100);

					var ctrl = sec.GetValueOrDefault("Control");
					if (!string.IsNullOrWhiteSpace(ctrl))
						entry.Control = ctrl.Trim();
				}
			}

			return index;
		}

		static string CleanSoundToken(string token)
		{
			if (string.IsNullOrWhiteSpace(token))
				return "";

			var clean = token.Trim().TrimStart('$', ':', '+');
			if (clean.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
				clean = clean[..^4];
			if (clean.EndsWith(".aud", StringComparison.OrdinalIgnoreCase))
				clean = clean[..^4];
			return clean.ToLowerInvariant();
		}

		/// <summary>
		/// Resolves a RA2 sound event key or comma-separated list (e.g. "105mmFire" or "GrizzlyVoiceSelect")
		/// into normalized sound stems (without extension) or .wav filenames.
		/// </summary>
		public List<string> ResolveSoundStems(string rawEventList)
		{
			var results = new List<string>();
			if (string.IsNullOrWhiteSpace(rawEventList))
				return results;

			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var item in rawEventList.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				if (item.Equals("none", StringComparison.OrdinalIgnoreCase) || item.Equals("<none>", StringComparison.OrdinalIgnoreCase))
					continue;

				if (entries.TryGetValue(item, out var entry) && entry.Sounds.Count > 0)
				{
					foreach (var stem in entry.Sounds)
						if (seen.Add(stem))
							results.Add(stem);
				}
				else
				{
					var direct = CleanSoundToken(item);
					if (!string.IsNullOrEmpty(direct) && seen.Add(direct))
						results.Add(direct);
				}
			}

			return results;
		}

		public string ResolveWeaponReportWavList(string rawReport)
		{
			var stems = ResolveSoundStems(rawReport);
			if (stems.Count == 0)
				return null;

			return string.Join(", ", stems.Select(s => s + ".wav"));
		}

		public string ResolveFirstExistingWav(IReadOnlyFileSystem fs, params string[] rawEvents)
		{
			if (rawEvents == null)
				return null;

			foreach (var raw in rawEvents)
			{
				if (string.IsNullOrWhiteSpace(raw))
					continue;

				foreach (var stem in ResolveSoundStems(raw))
				{
					var wav = stem + ".wav";
					if (fs == null || fs.Exists(wav))
						return wav;
				}
			}

			return null;
		}

		public string ResolveExistingWavList(IReadOnlyFileSystem fs, params string[] rawEvents)
		{
			if (rawEvents == null)
				return null;

			var results = new List<string>();
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var raw in rawEvents)
			{
				if (string.IsNullOrWhiteSpace(raw))
					continue;

				foreach (var stem in ResolveSoundStems(raw))
				{
					var wav = stem + ".wav";
					if ((fs == null || fs.Exists(wav)) && seen.Add(wav))
						results.Add(wav);
				}
			}

			return results.Count > 0 ? string.Join(", ", results) : null;
		}

		public RA2CompiledAudioResult Compile(
			IEnumerable<RA2VoiceCompileRequest> voiceRequests,
			HashSet<string> existingVoices,
			RA2ExternalModMode mode)
		{
			var voiceNodes = new List<MiniYamlNode>();
			var emittedVoices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			if (voiceRequests != null)
			{
				foreach (var req in voiceRequests)
				{
					if (string.IsNullOrWhiteSpace(req.VoiceSetName))
						continue;

					if (mode == RA2ExternalModMode.Overlay && existingVoices != null && existingVoices.Contains(req.VoiceSetName))
						continue;

					if (!emittedVoices.Add(req.VoiceSetName))
						continue;

					var voiceEntries = new List<MiniYamlNode>();

					void AddCategory(string openRaKey, string rawIni)
					{
						var stems = ResolveSoundStems(rawIni);
						if (stems.Count > 0)
							voiceEntries.Add(new MiniYamlNode(openRaKey, string.Join(", ", stems)));
					}

					AddCategory("Select", req.VoiceSelect);
					AddCategory("Move", req.VoiceMove);
					AddCategory("Attack", string.IsNullOrWhiteSpace(req.VoiceAttack) ? req.VoiceSpecialAttack : req.VoiceAttack);
					AddCategory("Feedback", req.VoiceFeedback);
					AddCategory("Harvest", req.VoiceHarvest);
					var dieStems = ResolveSoundStems(req.DieSound);
					if (dieStems.Count > 0)
						voiceEntries.Add(new MiniYamlNode("Die", string.Join(", ", dieStems)));
					else if (req.IsInfantry)
						voiceEntries.Add(new MiniYamlNode("Die", "igenmdia, igenmdib, igenmdic"));
					else
						voiceEntries.Add(new MiniYamlNode("Die", ""));

					if (voiceEntries.Count == 0)
						continue;

					var setChildren = new List<MiniYamlNode>();
					if (req.IsInfantry)
						setChildren.Add(new MiniYamlNode("Inherits@death", "^InfantryDeath"));
					setChildren.Add(new MiniYamlNode("DefaultVariant", ".wav"));
					setChildren.Add(new MiniYamlNode("Voices", new MiniYaml("", voiceEntries)));

					voiceNodes.Add(new MiniYamlNode(req.VoiceSetName, new MiniYaml("", setChildren)));
				}
			}

			// Compile general UI/Sound notifications into a dedicated "Sounds" notifications bank.
			var notifSoundEntries = new List<MiniYamlNode>();
			foreach (var kv in entries.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
			{
				if (kv.Value.Sounds.Count == 0)
					continue;

				// Include UI/building/superweapon notification events (non-voice general sounds)
				var k = kv.Key;
				if (k.StartsWith("Place", StringComparison.OrdinalIgnoreCase)
					|| k.StartsWith("Sell", StringComparison.OrdinalIgnoreCase)
					|| k.StartsWith("Chrono", StringComparison.OrdinalIgnoreCase)
					|| k.StartsWith("IronCurtain", StringComparison.OrdinalIgnoreCase)
					|| k.StartsWith("Nuclear", StringComparison.OrdinalIgnoreCase)
					|| k.StartsWith("Lightning", StringComparison.OrdinalIgnoreCase)
					|| k.StartsWith("Psychic", StringComparison.OrdinalIgnoreCase)
					|| k.StartsWith("Radar", StringComparison.OrdinalIgnoreCase)
					|| k.StartsWith("Click", StringComparison.OrdinalIgnoreCase)
					|| k.StartsWith("Button", StringComparison.OrdinalIgnoreCase)
					|| k.StartsWith("Eva", StringComparison.OrdinalIgnoreCase))
				{
					notifSoundEntries.Add(new MiniYamlNode(k, string.Join(", ", kv.Value.Sounds)));
				}
			}

			var notifNodes = new List<MiniYamlNode>();
			if (notifSoundEntries.Count > 0)
			{
				notifNodes.Add(new MiniYamlNode("Sounds", new MiniYaml("", new List<MiniYamlNode>
				{
					new("DefaultVariant", ".wav"),
					new("Notifications", new MiniYaml("", notifSoundEntries))
				})));
			}

			return new RA2CompiledAudioResult
			{
				VoiceNodes = voiceNodes,
				NotificationNodes = notifNodes
			};
		}
	}
}
