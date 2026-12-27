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
using OpenRA.FileSystem;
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
			RA2ArtIniIndex artIndex = null,
			List<MiniYamlNode> extraWeaponNodes = null,
			HashSet<string> emittedWeaponKeys = null)
		{
			var nodes = new List<MiniYamlNode>();

			var damage = Math.Clamp(ParseInt(sec.GetValueOrDefault("Damage"), 25), -100_000, 100_000);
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

			var minRangeVal = ParseDouble(sec.GetValueOrDefault("MinimumRange"), 0.0);
			if (minRangeVal > 0.0)
			{
				var mc = Math.Clamp(minRangeVal, 0.25, 32.0);
				var mw = (int)Math.Floor(mc);
				var mf = (int)Math.Round((mc - mw) * 1024);
				if (mf >= 1024)
				{
					mw++;
					mf = 0;
				}
				nodes.Add(new MiniYamlNode("MinRange", $"{mw}c{mf}"));
			}

			// Phobos ROF.RandomDelay=min,max
			var rofRandom = sec.GetValueOrDefault("ROF.RandomDelay")?.Trim();
			if (!string.IsNullOrWhiteSpace(rofRandom))
			{
				var rParts = rofRandom.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
				if (rParts.Length >= 2
					&& int.TryParse(rParts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rMin)
					&& int.TryParse(rParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rMax))
				{
					if (rMax < rMin)
						(rMin, rMax) = (rMax, rMin);
					nodes.Add(new MiniYamlNode("ReloadDelayRandom", $"{Math.Clamp(rMin, -500, 500)}, {Math.Clamp(rMax, -500, 500)}"));
				}
				else if (rParts.Length == 1
					&& int.TryParse(rParts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rSingle)
					&& rSingle != 0)
				{
					nodes.Add(new MiniYamlNode("ReloadDelayRandom", $"0, {Math.Clamp(Math.Abs(rSingle), 1, 500)}"));
				}
			}

			// Phobos OmniFire=yes
			if (IsYes(sec.GetValueOrDefault("OmniFire")))
				nodes.Add(new MiniYamlNode("OmniFire", "true"));

			var burst = Math.Clamp(ParseInt(sec.GetValueOrDefault("Burst"), 1), 1, 50);
			if (burst > 1)
			{
				nodes.Add(new MiniYamlNode("Burst", burst.ToString(CultureInfo.InvariantCulture)));

				// Phobos Burst.Delays=d1,d2,... (OpenRA requires length 1 or Burst - 1)
				var burstDelaysRaw = sec.GetValueOrDefault("Burst.Delays")?.Trim();
				if (!string.IsNullOrWhiteSpace(burstDelaysRaw))
				{
					var parsed = new List<int>();
					foreach (var tok in burstDelaysRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
					{
						if (int.TryParse(tok, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d))
							parsed.Add(d < 0 ? 4 : Math.Clamp(d, 0, 500));
					}

					if (parsed.Count == 1)
					{
						nodes.Add(new MiniYamlNode("BurstDelays", parsed[0].ToString(CultureInfo.InvariantCulture)));
					}
					else if (parsed.Count > 1)
					{
						var needed = burst - 1;
						var normalized = new int[needed];
						for (var i = 0; i < needed; i++)
							normalized[i] = i < parsed.Count ? parsed[i] : parsed[^1];
						nodes.Add(new MiniYamlNode("BurstDelays", string.Join(", ", normalized.Select(v => v.ToString(CultureInfo.InvariantCulture)))));
					}
				}
			}

			var reportWavs = soundIndex.ResolveWeaponReportWavList(sec.GetValueOrDefault("Report"));
			if (!string.IsNullOrWhiteSpace(reportWavs))
				nodes.Add(new MiniYamlNode("Report", reportWavs));

			// Projectile (including Phobos Custom Trajectories: Straight, Bombard, Meteor, Parabola)
			var projId = sec.GetValueOrDefault("Projectile")?.Trim();
			var projSec = !string.IsNullOrEmpty(projId) ? rulesDoc.GetSectionOrNull(projId) : null;
			var isInviso = projSec != null && IsYes(projSec.GetValueOrDefault("Inviso"));
			var isArcing = projSec != null && IsYes(projSec.GetValueOrDefault("Arcing"));
			var isAA = projSec != null && IsYes(projSec.GetValueOrDefault("AA"));
			var isAG = projSec == null || !projSec.GetValueOrDefault("AG", "yes").Equals("no", StringComparison.OrdinalIgnoreCase);
			var isLaser = IsYes(sec.GetValueOrDefault("IsLaser"));
			var rot = projSec != null ? ParseInt(projSec.GetValueOrDefault("ROT"), 0) : 0;
			var rawTrajectory = projSec?.GetValueOrDefault("Trajectory")?.Trim();

			var validTargets = new List<string>();
			if (isAG) validTargets.Add("Ground");
			if (isAA) validTargets.Add("Air");
			if (validTargets.Count == 0) validTargets.Add("Ground");
			nodes.Add(new MiniYamlNode("ValidTargets", string.Join(", ", validTargets)));

			var projImage = projSec?.GetValueOrDefault("Image")?.Trim();
			var validProjImage = !string.IsNullOrWhiteSpace(projImage)
				&& !projImage.Equals("none", StringComparison.OrdinalIgnoreCase)
				&& !projImage.Equals("inviso", StringComparison.OrdinalIgnoreCase)
				&& (fs == null || artIndex == null || artIndex.HasValidAnimSprite(fs, projImage))
				? projImage.ToLowerInvariant()
				: null;

			if (!string.IsNullOrEmpty(rawTrajectory) && TryMapPhobosTrajectory(rawTrajectory, out var trajName))
			{
				var speed = Math.Clamp(ParseInt(projSec.GetValueOrDefault("Trajectory.Speed") ?? sec.GetValueOrDefault("Speed"), 40), 5, 250);
				var trajChildren = new List<MiniYamlNode>
				{
					new("Trajectory", trajName),
					new("Speed", (speed * 10).ToString(CultureInfo.InvariantCulture))
				};

				var heightRaw = projSec.GetValueOrDefault("Trajectory.Bombard.Height")
					?? projSec.GetValueOrDefault("Trajectory.Meteor.Height")
					?? projSec.GetValueOrDefault("Trajectory.Parabola.MaxHeight");
				var height = ParseInt(heightRaw, 0);
				if (height > 0)
					trajChildren.Add(new MiniYamlNode("Height", Math.Clamp(height * 4, 512, 32768).ToString(CultureInfo.InvariantCulture)));

				var meteorRange = ParseDouble(projSec.GetValueOrDefault("Trajectory.Meteor.Range"), 0.0);
				if (meteorRange > 0.0)
					trajChildren.Add(new MiniYamlNode("MeteorRange", ((int)Math.Round(Math.Clamp(meteorRange, 0.5, 20.0) * 1024)).ToString(CultureInfo.InvariantCulture)));

				if (IsYes(projSec.GetValueOrDefault("Trajectory.Bombard.FreeFallOnTarget")))
					trajChildren.Add(new MiniYamlNode("FreeFallOnTarget", "true"));

				if (IsYes(projSec.GetValueOrDefault("Trajectory.Straight.PassThrough")))
					trajChildren.Add(new MiniYamlNode("PassThrough", "true"));

				var bounceCount = ParseInt(projSec.GetValueOrDefault("Trajectory.Parabola.BounceTimes"), 0);
				if (bounceCount > 0)
					trajChildren.Add(new MiniYamlNode("BounceCount", Math.Clamp(bounceCount, 1, 10).ToString(CultureInfo.InvariantCulture)));

				var launchAngle = ParseInt(projSec.GetValueOrDefault("Trajectory.Parabola.LaunchAngle"), 0);
				if (launchAngle > 0)
					trajChildren.Add(new MiniYamlNode("LaunchAngle", Math.Clamp(launchAngle * 1024 / 360, 16, 240).ToString(CultureInfo.InvariantCulture)));

				if (!string.IsNullOrEmpty(validProjImage))
					trajChildren.Add(new MiniYamlNode("Image", validProjImage));

				nodes.Add(new MiniYamlNode("Projectile", new MiniYaml("PhobosTrajectoryProjectile", trajChildren)));
			}
			else if (isLaser)
			{
				var laserDur = Math.Clamp(ParseInt(sec.GetValueOrDefault("LaserDuration"), 12), 2, 120);
				var laserThick = Math.Clamp(ParseInt(sec.GetValueOrDefault("LaserThickness"), 3) * 24, 32, 384);
				var laserChildren = new List<MiniYamlNode>
				{
					new("Width", laserThick.ToString(CultureInfo.InvariantCulture)),
					new("Duration", laserDur.ToString(CultureInfo.InvariantCulture))
				};
				var innerColor = sec.GetValueOrDefault("LaserInnerColor")?.Trim();
				if (!string.IsNullOrWhiteSpace(innerColor))
					laserChildren.Add(new MiniYamlNode("Color", RA2AresPhobosCompiler.NormalizeColorHexPublic(innerColor)));
				else if (IsYes(sec.GetValueOrDefault("IsHouseColor")))
					laserChildren.Add(new MiniYamlNode("UsePlayerColor", "true"));

				nodes.Add(new MiniYamlNode("Projectile", new MiniYaml("LaserZap", laserChildren)));
			}
			else if (isInviso)
			{
				nodes.Add(new MiniYamlNode("Projectile", new MiniYaml("InstantHit", new List<MiniYamlNode>
				{
					new("Blockable", "false")
				})));
			}
			else if (rot > 0)
			{
				var speed = Math.Clamp(ParseInt(sec.GetValueOrDefault("Speed"), 40), 5, 200);
				var missileChildren = new List<MiniYamlNode>
				{
					new("Speed", Math.Clamp(speed * 8, 64, 1500).ToString(CultureInfo.InvariantCulture)),
					new("HorizontalRateOfTurn", Math.Clamp(rot * 4, 8, 256).ToString(CultureInfo.InvariantCulture)),
					new("CloseEnough", "298")
				};
				if (!string.IsNullOrEmpty(validProjImage))
					missileChildren.Add(new MiniYamlNode("Image", validProjImage));
				nodes.Add(new MiniYamlNode("Projectile", new MiniYaml("Missile", missileChildren)));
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
				if (!string.IsNullOrEmpty(validProjImage))
					projChildren.Add(new MiniYamlNode("Image", validProjImage));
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

			// Full Ares & Phobos warhead extensions
			RA2AresPhobosCompiler.AppendWarheadAresPhobosEffects(
				weaponId,
				sec,
				whSec,
				rulesDoc,
				nodes,
				primaryDamageWh,
				spreadWDist,
				fs,
				artIndex,
				soundIndex,
				extraWeaponNodes,
				emittedWeaponKeys);

			return new MiniYamlNode(weaponId, new MiniYaml("", nodes));
		}

		static bool TryMapPhobosTrajectory(string raw, out string trajectoryName)
		{
			trajectoryName = null;
			if (string.IsNullOrWhiteSpace(raw))
				return false;

			switch (raw.Trim().ToLowerInvariant())
			{
				case "straight":
					trajectoryName = "Straight";
					return true;
				case "bombard":
					trajectoryName = "Bombard";
					return true;
				case "meteor":
					trajectoryName = "Meteor";
					return true;
				case "parabola":
					trajectoryName = "Parabola";
					return true;
				default:
					return false;
			}
		}
	}
}
