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
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public readonly record struct RA2MapSmudgeEntry(CPos Cell, string LayerType, string Sequence, int Depth);

	/// <summary>
	/// Whitelisted world trait that populates <see cref="SmudgeLayerInfo.InitialSmudges"/> from map rules
	/// without flagging maps as defining unsafe custom rules in multiplayer lobbies.
	/// </summary>
	[TraitLocation(SystemActors.World)]
	public sealed class RA2MapSmudgesInfo : TraitInfo, ILobbyCustomRulesIgnore, IRulesetLoaded
	{
		[FieldLoader.LoadUsing(nameof(LoadInitialSmudges))]
		public readonly IReadOnlyList<RA2MapSmudgeEntry> InitialSmudges = Array.Empty<RA2MapSmudgeEntry>();

		public static object LoadInitialSmudges(MiniYaml yaml)
		{
			var dict = yaml.ToDictionary();
			if (!dict.TryGetValue("InitialSmudges", out var smudgesYaml) || smudgesYaml.Nodes.Count == 0)
				return Array.Empty<RA2MapSmudgeEntry>();

			var list = new List<RA2MapSmudgeEntry>(smudgesYaml.Nodes.Count);
			foreach (var node in smudgesYaml.Nodes)
			{
				if (string.IsNullOrWhiteSpace(node.Key) || string.IsNullOrWhiteSpace(node.Value?.Value))
					continue;

				var keyParts = node.Key.Split(',');
				var valParts = node.Value.Value.Split(',');
				if (keyParts.Length < 2 || valParts.Length < 2)
					continue;

				if (!int.TryParse(keyParts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cx) ||
					!int.TryParse(keyParts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cy))
					continue;

				var layerType = valParts[0].Trim();
				var sequence = valParts[1].Trim();
				var depth = valParts.Length >= 3 && int.TryParse(valParts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : 0;
				list.Add(new RA2MapSmudgeEntry(new CPos(cx, cy), layerType, sequence, depth));
			}

			return list;
		}

		public void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			if (InitialSmudges.Count == 0)
				return;

			var layersByType = ai.TraitInfos<SmudgeLayerInfo>()
				.GroupBy(l => l.Type, StringComparer.OrdinalIgnoreCase)
				.ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

			foreach (var entry in InitialSmudges)
			{
				if (layersByType.TryGetValue(entry.LayerType, out var layer))
					layer.InitialSmudges[entry.Cell] = new MapSmudge { Type = entry.Sequence, Depth = entry.Depth };
			}
		}

		public override object Create(ActorInitializer init) => new RA2MapSmudges();
	}

	public sealed class RA2MapSmudges { }
}
