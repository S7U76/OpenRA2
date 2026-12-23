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
using System.Numerics;

namespace OpenRA.Mods.RA2.FileFormats.Mpr
{
	public sealed class MprMappedRuleOverrides
	{
		public static readonly MprMappedRuleOverrides Empty = new(
			Array.Empty<MiniYamlNode>(),
			Array.Empty<MiniYamlNode>(),
			Array.Empty<MiniYamlNode>(),
			Array.Empty<MiniYamlNode>());

		public IReadOnlyList<MiniYamlNode> ActorRuleNodes { get; }
		public IReadOnlyList<MiniYamlNode> WorldTraitNodes { get; }
		public IReadOnlyList<MiniYamlNode> BasePlayerTraitNodes { get; }
		public IReadOnlyList<MiniYamlNode> WeaponNodes { get; }

		public MprMappedRuleOverrides(
			IReadOnlyList<MiniYamlNode> actorRuleNodes,
			IReadOnlyList<MiniYamlNode> worldTraitNodes,
			IReadOnlyList<MiniYamlNode> basePlayerTraitNodes,
			IReadOnlyList<MiniYamlNode> weaponNodes)
		{
			ActorRuleNodes = actorRuleNodes;
			WorldTraitNodes = worldTraitNodes;
			BasePlayerTraitNodes = basePlayerTraitNodes;
			WeaponNodes = weaponNodes;
		}
	}
}
