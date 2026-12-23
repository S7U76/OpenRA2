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
using OpenRA.FileSystem;
using OpenRA.Mods.RA2.FileFormats;
using OpenRA.Mods.RA2.FileFormats.Mpr;

namespace OpenRA.Mods.RA2.Mods
{
	public static partial class RA2IniModLoader
	{
		static MiniYamlNode SynthesizeWeaponNode(
			string weaponId,
			MprIniSection sec,
			MprIniDocument rulesDoc,
			RA2SoundIniIndex soundIndex,
			IReadOnlyFileSystem fs = null,
			RA2ArtIniIndex artIndex = null)
		{
			var nodes = new List<MiniYamlNode>();

			var damage = Math.Clamp(ParseInt(sec.GetValueOrDefault("Damage"), 25), 0, 100_000);
			var rof = Math.Clamp(ParseInt(sec.GetValueOrDefault("ROF"), 50), 1, 5000);
			var rangeVal = ParseDouble(sec.GetValueOrDefault("Range"), 5.0);
			var rangeCells = Math.Clamp(rangeVal, 0.5, 64.0);
			var wholeCells = (int)Math.Floor(rangeCells);
			var fracCells = (int)Math.Round((rangeCells - wholeCells) * 1024);
			if (fracCells >= 1024)
			{
				wholeCells++;
				fracCells = 0;
			}

			nodes.Add(new MiniYamlNode("ReloadDelay", rof.ToString(CultureInfo.InvariantCulture)));
			nodes.Add(new MiniYamlNode("Range", $"{wholeCells}c{fracCells}"));

			var burst = ParseInt(sec.GetValueOrDefault("Burst"), 1);
			if (burst > 1 && burst <= 50)
				nodes.Add(new MiniYamlNode("Burst", burst.ToString(CultureInfo.InvariantCulture)));

			var reportWavs = soundIndex.ResolveWeaponReportWavList(sec.GetValueOrDefault("Report"));
			if (!string.IsNullOrWhiteSpace(reportWavs))
				nodes.Add(new MiniYamlNode("Report", reportWavs));

			// Projectile
			var projId = sec.GetValueOrDefault("Projectile")?.Trim();
			var projSec = !string.IsNullOrEmpty(projId) ? rulesDoc.GetSectionOrNull(projId) : null;
			var isInviso = projSec != null && IsYes(projSec.GetValueOrDefault("Inviso"));
			var isArcing = projSec != null && IsYes(projSec.GetValueOrDefault("Arcing"));
			var isAA = projSec != null && IsYes(projSec.GetValueOrDefault("AA"));
			var isAG = projSec == null || !projSec.GetValueOrDefault("AG", "yes").Equals("no", StringComparison.OrdinalIgnoreCase);
			var isLaser = IsYes(sec.GetValueOrDefault("IsLaser"));

			var validTargets = new List<string>();
			if (isAG) validTargets.Add("Ground");
			if (isAA) validTargets.Add("Air");
			if (validTargets.Count == 0) validTargets.Add("Ground");
			nodes.Add(new MiniYamlNode("ValidTargets", string.Join(", ", validTargets)));

			if (isLaser)
			{
				nodes.Add(new MiniYamlNode("Projectile", new MiniYaml("LaserZap", new List<MiniYamlNode>
				{
					new("Width", "64"),
					new("Duration", "10")
				})));
			}
			else if (isInviso)
			{
				nodes.Add(new MiniYamlNode("Projectile", new MiniYaml("InstantHit", new List<MiniYamlNode>
				{
					new("Blockable", "false")
				})));
			}
			else
			{
				var speed = Math.Clamp(ParseInt(sec.GetValueOrDefault("Speed"), 40), 5, 200);
				var projChildren = new List<MiniYamlNode>
				{
					new("Speed", $"{Math.Max(1, speed / 4)}c0")
				};
				if (isArcing)
					projChildren.Add(new MiniYamlNode("LaunchAngle", "62"));
				nodes.Add(new MiniYamlNode("Projectile", new MiniYaml("Bullet", projChildren)));
			}

			// Warhead
			var whId = sec.GetValueOrDefault("Warhead")?.Trim();
			var whSec = !string.IsNullOrEmpty(whId) ? rulesDoc.GetSectionOrNull(whId) : null;
			var spreadCells = ParseDouble(whSec?.GetValueOrDefault("CellSpread"), 0.5);
			var spreadWDist = Math.Clamp((int)Math.Round(spreadCells * 1024), 64, 8192);

			var whChildren = new List<MiniYamlNode>
			{
				new("Spread", spreadWDist.ToString(CultureInfo.InvariantCulture)),
				new("Damage", damage.ToString(CultureInfo.InvariantCulture)),
				new("ValidTargets", string.Join(", ", validTargets))
			};

			var versesRaw = whSec?.GetValueOrDefault("Verses");
			if (!string.IsNullOrWhiteSpace(versesRaw))
			{
				var tokens = versesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
				var versusNodes = new List<MiniYamlNode>();
				for (var i = 0; i < Math.Min(tokens.Length, ArmorOrder.Length); i++)
				{
					var pctStr = tokens[i].TrimEnd('%');
					if (int.TryParse(pctStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct))
						versusNodes.Add(new MiniYamlNode(ArmorOrder[i], Math.Clamp(pct, 0, 1000).ToString(CultureInfo.InvariantCulture)));
				}

				if (versusNodes.Count > 0)
					whChildren.Add(new MiniYamlNode("Versus", new MiniYaml("", versusNodes)));
			}

			var primaryDamageWh = new MiniYamlNode("Warhead@1Dam", new MiniYaml("SpreadDamage", whChildren));
			nodes.Add(primaryDamageWh);

			// Ares & Phobos warhead extensions (Crit.*, Shield.*, EMP.*, AttachEffect.*, KillDriver, Abductor, Hijacker, AnimList)
			RA2AresPhobosCompiler.AppendWarheadAresPhobosEffects(weaponId, sec, whSec, rulesDoc, nodes, primaryDamageWh, spreadWDist, fs, artIndex, soundIndex);

			return new MiniYamlNode(weaponId, new MiniYaml("", nodes));
		}
	}
}
