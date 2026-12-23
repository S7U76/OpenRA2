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
using System.Linq;
using OpenRA.Effects;
using OpenRA.GameRules;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Warheads
{
	public sealed class Ra2ImpactSmudgeWarhead : Warhead
	{
		// Classic RA2 smudge placement (AnimList, animation, placement).
		// Each frame is the first maximum-area frame of the stock SHP.
		public enum Animation { None, Clsn16, Clsn22, Clsn30, Clsn42, Clsn58, Explosml, Explomed, Explolrg, Explolb, Twlt36, Twlt70, NukeBall }

		public readonly Animation[] Animations = Array.Empty<Animation>();
		public readonly int ImpactDamage = 0;
		public readonly bool Conventional = false;

		readonly struct Mark
		{
			public readonly string Layer;
			public readonly string Sequence;
			public readonly int Width;
			public readonly int Height;

			public Mark(string layer, string sequence, int width, int height)
			{
				Layer = layer;
				Sequence = sequence;
				Width = width;
				Height = height;
			}
			public CPos[] Footprint(CPos anchor)
			{
				var cells = new CPos[Width * Height];
				for (var y = 0; y < Height; y++)
					for (var x = 0; x < Width; x++)
						cells[y * Width + x] = anchor + new CVec(x, y);

				return cells;
			}
		}

		static readonly Mark[] Craters = Enumerable.Range(1, 12)
			.Select(i => new Mark(i <= 6 ? "SmallCrater" : i <= 10 ? "MediumCrater" : "LargeCrater",
				$"cr{i}", i >= 11 ? 2 : 1, i >= 11 ? 2 : 1)).ToArray();
		static readonly Mark[] Scorches = Enumerable.Range(1, 12)
			.Select(i => new Mark(i <= 6 ? "SmallScorch" : i <= 10 ? "MediumScorch" : "LargeScorch",
				$"sc{i}", i is 7 or 8 or >= 11 ? 2 : 1, i >= 9 ? 2 : 1)).ToArray();

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (target.Type == TargetType.Invalid || Animations.Length == 0)
				return;

			var world = args.SourceActor.World;
			var pos = target.CenterPosition;
			var anchor = world.Map.CellContaining(pos);
			if (!world.Map.ContainsPlayableCell(anchor)
				|| (Conventional && world.Map.GetTerrainInfo(anchor).Type == "Water"))
				return;

			var damage = ImpactDamage == 0 ? 0 : Util.ApplyPercentageModifiers(ImpactDamage, args.DamageModifiers);
			if (ImpactDamage != 0 && damage <= 0)
				return;

			var animation = Animations[Math.Clamp(damage / 25, 0, Animations.Length - 1)];
			if (animation == Animation.NukeBall)
			{
				world.AddFrameEndTask(w => Place(w, pos, animation));
				return;
			}

			var delay = animation switch
			{
				Animation.Clsn16 => 14,
				Animation.Clsn22 => 12,
				Animation.Clsn30 => 16,
				Animation.Clsn42 => 20,
				Animation.Clsn58 => 28,
				Animation.Explosml or Animation.Explomed => 11,
				Animation.Explolrg or Animation.Explolb => 17,
				Animation.Twlt36 => 13,
				Animation.Twlt70 => 32,
				_ => 0
			};

			if (delay > 0)
				world.AddFrameEndTask(w => w.Add(new DelayedAction(delay, () => Place(world, pos, animation))));
		}

		public static void PlaceNuclearCrater(World world, WPos position) => Place(world, position, Animation.NukeBall);

		public static void DelayLightningSmudge(World world, WPos position) =>
			world.AddFrameEndTask(w => w.Add(new DelayedAction(17, () => Place(w, position, Animation.Explolb))));

		public static void DelayTwlt36Smudge(World world, WPos position) =>
			world.AddFrameEndTask(w => w.Add(new DelayedAction(13, () => Place(w, position, Animation.Twlt36))));

		static void Place(World world, WPos pos, Animation animation)
		{
			// 30 RA2 leptons at four OpenRA units per lepton.
			if (world.Map.DistanceAboveTerrain(pos).Length >= 120)
				return;

			var anchor = world.Map.CellContaining(pos);
			var forceBig = animation == Animation.NukeBall;
			var largeFrame = animation is Animation.Clsn42 or Animation.Clsn58 or Animation.Explomed
				or Animation.Explolrg or Animation.Explolb or Animation.Twlt70;

			// Crater=yes and Scorch=yes together choose one of the two with equal probability.
			var canScorch = animation is Animation.Explosml or Animation.Explomed
				or Animation.Explolrg or Animation.Explolb or Animation.Twlt36 or Animation.Twlt70;
			var variants = canScorch && world.LocalRandom.Next(2) == 0 ? Scorches : Craters;
			var layers = world.WorldActor.TraitsImplementing<SmudgeLayer>().ToArray();
			var buildings = world.WorldActor.Trait<BuildingInfluence>();
			var resources = world.WorldActor.TraitOrDefault<IResourceLayer>();

			bool CanPlaceOn(CPos cell)
			{
				var map = world.Map;
				if (!map.ContainsPlayableCell(cell) || !IsMorphable(map.Tileset, map.Tiles[cell].Type))
					return false;

				var land = map.GetTerrainInfo(cell).Type;
				return land is not ("Water" or "Bridge")
					&& (forceBig || !buildings.GetBuildingsAt(cell).Any(a => !a.IsDead))
					&& (resources == null || resources.GetResource(cell).Type == null)
					&& !layers.Any(layer => layer.HasSmudge(cell));
			}

			var candidates = variants.Where(v => v.Footprint(anchor).All(CanPlaceOn)).ToArray();
			var preferred = candidates.Where(v => forceBig ? v.Width > 1 && v.Height > 1 : largeFrame || v.Width == 1 && v.Height == 1).ToArray();
			if (preferred.Length > 0)
				candidates = preferred;
			if (candidates.Length == 0)
				return;

			var mark = candidates[world.LocalRandom.Next(candidates.Length)];
			layers.First(layer => layer.Info.Type == mark.Layer).AddFootprintSmudge(anchor, mark.Sequence, mark.Footprint(anchor));
		}

		// Flattened TileSet IDs with Morphable=yes in local.mix/{temperat,snow,urban}.ini.
		static bool IsMorphable(string tileset, int tile) => tile is >= 0 and <= 48 or >= 131 and <= 147 or >= 404 and <= 413
			|| (tileset == "SNOW" ? tile is >= 444 and <= 467 or >= 472 and <= 486
				: tile is >= 510 and <= 533 or >= 551 and <= 565);
	}
}
