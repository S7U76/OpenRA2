#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License as
 * published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public sealed class Ra2ShroudTest
	{
		const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

		static T Empty<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
		static void Set(object obj, string field, object value)
		{
			var t = obj.GetType();
			var f = t.GetField(field, InstanceFields) ?? t.GetField($"<{field}>k__BackingField", InstanceFields);
			f.SetValue(obj, value);
		}

		sealed class ShroudFixture
		{
			public readonly Map Map;
			public readonly World World = Empty<World>();
			public readonly Player Player = Empty<Player>();
			public readonly Actor PlayerActor = Empty<Actor>();
			public readonly Shroud Shroud;
			public readonly CellLayer<byte> ProjectedHeight;

			public ShroudFixture(int width = 32, int height = 32, bool fogEnabled = false, bool ra2Behavior = true)
			{
				Map = Empty<Map>();
				var grid = new MapGrid(new MiniYaml("", MiniYaml.FromString("Type: RectangularIsometric")));
				Set(Map, "Grid", grid);
				Set(Map, "<MapSize>k__BackingField", new int2(width, height));
				Set(Map, "Bounds", new Rectangle(1, 1, width - 2, height - 2));

				var shroudCells = new List<PPos>(width * height);
				for (var v = 0; v < height; v++)
					for (var u = 0; u < width; u++)
						shroudCells.Add(new PPos(u, v));
				Set(Map, "<ShroudCells>k__BackingField", shroudCells.ToArray());

				ProjectedHeight = new CellLayer<byte>(Map);
				Set(Map, "projectedHeight", ProjectedHeight);
				Set(Map, "<Height>k__BackingField", new CellLayer<byte>(Map));
				Set(Map, "<Ramp>k__BackingField", new CellLayer<byte>(Map));

				Set(World, "Map", Map);
				Set(Player, "PlayerActor", PlayerActor);
				Set(PlayerActor, "World", World);
				Set(PlayerActor, "<Owner>k__BackingField", Player);

				var info = new ShroudInfo();
				Set(info, nameof(ShroudInfo.FogCheckboxEnabled), fogEnabled);
				Set(info, nameof(ShroudInfo.Ra2ShroudBehavior), ra2Behavior);

				Shroud = new Shroud(PlayerActor, info);
				Set(Shroud, "fogEnabled", fogEnabled);
				Shroud.OnShroudChanged += _ => { };
			}

			public void Tick(int tick)
			{
				Set(World, "<WorldTick>k__BackingField", tick);
				((ITick)Shroud).Tick(PlayerActor);
			}
		}

		[Test]
		public void NoFogModeHidesUnexploredShroudAndShowsExploredCells()
		{
			var f = new ShroudFixture(fogEnabled: false, ra2Behavior: true);
			var cell = new PPos(5, 5);
			var unexplored = new PPos(10, 10);
			var unit = new object();

			f.Tick(1);
			Assert.That(f.Shroud.FogEnabled, Is.False);
			Assert.That(f.Shroud.IsExplored(cell), Is.False);
			Assert.That(f.Shroud.IsVisible(cell), Is.False, "Unexplored black shroud must not report visible when Fog is off.");

			// Unit reveals cell, then moves away: cell stays explored AND visible (no Fog of War).
			f.Shroud.AddSource(unit, Shroud.SourceType.Visibility, new[] { cell });
			f.Tick(2);
			Assert.That(f.Shroud.IsExplored(cell), Is.True);
			Assert.That(f.Shroud.IsVisible(cell), Is.True);

			f.Shroud.RemoveSource(unit);
			f.Tick(3);
			Assert.That(f.Shroud.IsExplored(cell), Is.True);
			Assert.That(f.Shroud.IsVisible(cell), Is.True, "Explored cell stays live-visible after unit leaves when Fog is off.");
			Assert.That(f.Shroud.IsVisible(unexplored), Is.False);

			// ShroudRenderer uses GetVisibility: Visible flag stays set so zero fog tiles render.
			Assert.That(f.Shroud.GetVisibility(cell), Is.EqualTo(Shroud.CellVisibility.Explored | Shroud.CellVisibility.Visible));
		}

		[Test]
		public void GapGeneratorErasesExplorationAndStaysShroudedAfterDisableWithoutSpySat()
		{
			var f = new ShroudFixture(fogEnabled: false, ra2Behavior: true);
			var cell = new PPos(8, 8);
			var scout = new object();
			var gap = new object();

			// 1. Scout explores cell and leaves.
			f.Shroud.AddSource(scout, Shroud.SourceType.Visibility, new[] { cell });
			f.Tick(1);
			f.Shroud.RemoveSource(scout);
			f.Tick(2);
			Assert.That(f.Shroud.IsExplored(cell), Is.True);

			// 2. Enemy Gap Generator turns ON -> erases exploration back to black shroud.
			f.Shroud.AddSource(gap, Shroud.SourceType.Shroud, new[] { cell });
			f.Tick(3);
			Assert.That(f.Shroud.IsExplored(cell), Is.False);
			Assert.That(f.Shroud.IsVisible(cell), Is.False);

			// 3. Scout walks into active Gap -> reveals cell while present.
			f.Shroud.AddSource(scout, Shroud.SourceType.Visibility, new[] { cell });
			f.Tick(4);
			Assert.That(f.Shroud.IsExplored(cell), Is.True);
			Assert.That(f.Shroud.IsVisible(cell), Is.True);

			// 4. Scout leaves active Gap -> immediately re-shrouded.
			f.Shroud.RemoveSource(scout);
			f.Tick(5);
			Assert.That(f.Shroud.IsExplored(cell), Is.False);

			// 5. Gap Generator loses power / is destroyed (no SpySat) -> STAYS black shroud.
			f.Shroud.RemoveSource(gap);
			f.Tick(6);
			Assert.That(f.Shroud.IsExplored(cell), Is.False, "Without SpySat, disabling a Gap Generator must leave cells shrouded.");
			Assert.That(f.Shroud.IsVisible(cell), Is.False);
		}

		[Test]
		public void GapGeneratorAndSpySatInteractionMatchesRa21006()
		{
			var f = new ShroudFixture(fogEnabled: false, ra2Behavior: true);
			var gapCell = new PPos(8, 8);
			var openCell = new PPos(12, 12);
			var unitCell = new PPos(4, 4);
			var spySat = new object();
			var gap1 = new object();
			var gap2 = new object();
			var unit = new object();

			f.Shroud.AddSource(unit, Shroud.SourceType.Visibility, new[] { unitCell });

			// 1. Gap1 already active before SpySat comes online -> SpySat reveals openCell, NOT gapCell.
			f.Shroud.AddSource(gap1, Shroud.SourceType.Shroud, new[] { gapCell });
			f.Shroud.AddSource(spySat, Shroud.SourceType.PassiveVisibility, new[] { gapCell, openCell, unitCell });
			f.Tick(1);
			Assert.That(f.Shroud.IsExplored(openCell), Is.True);
			Assert.That(f.Shroud.IsExplored(gapCell), Is.False, "Active enemy Gap must stay shrouded when SpySat turns on.");

			// 2. Overlapping Gap2 added, then Gap1 disabled -> still shrouded while Gap2 remains active.
			f.Shroud.AddSource(gap2, Shroud.SourceType.Shroud, new[] { gapCell });
			f.Shroud.RemoveSource(gap1);
			f.Tick(2);
			Assert.That(f.Shroud.IsExplored(gapCell), Is.False);

			// 3. Last Gap2 disabled while SpySat is active -> auto-reveals immediately.
			f.Shroud.RemoveSource(gap2);
			f.Tick(3);
			Assert.That(f.Shroud.IsExplored(gapCell), Is.True, "Disabling last Gap with active SpySat must auto-reveal the cells.");

			// 4. SpySat lost -> ResetExploration re-shrouds map except active unit sight.
			f.Shroud.RemoveSource(spySat);
			Assert.That(f.Shroud.HasPassiveVisibilitySource, Is.False);
			f.Shroud.ResetExploration();
			f.Tick(4);
			Assert.That(f.Shroud.IsExplored(openCell), Is.False);
			Assert.That(f.Shroud.IsExplored(gapCell), Is.False);
			Assert.That(f.Shroud.IsExplored(unitCell), Is.True, "Active unit sight must remain revealed after SpySat Reshroud.");
		}

		[Test]
		public void Ra2ProjectedCellsInRangeMatchesIntegerCircleAndRevealByHeight()
		{
			var f = new ShroudFixture(width: 40, height: 40, fogEnabled: false, ra2Behavior: true);
			var centerCell = new MPos(20, 20).ToCPos(f.Map);
			var centerPos = f.Map.CenterOfCell(centerCell);

			// Verify exact dx^2 + dy^2 < (r + 1)^2 circle for r = 5 (maxDistSq = 36).
			var cells = new HashSet<PPos>(Shroud.Ra2ProjectedCellsInRange(f.Map, centerPos, radiusCells: 5, maxHeightDelta: -1));
			var insideEdge = (PPos)(centerCell + new CVec(5, 3)).ToMPos(f.Map); // 25 + 9 = 34 < 36
			var outsideEdge = (PPos)(centerCell + new CVec(6, 0)).ToMPos(f.Map); // 36 >= 36
			var outsideDiag = (PPos)(centerCell + new CVec(5, 4)).ToMPos(f.Map); // 25 + 16 = 41 >= 36
			Assert.That(cells.Contains(insideEdge), Is.True);
			Assert.That(cells.Contains(outsideEdge), Is.False);
			Assert.That(cells.Contains(outsideDiag), Is.False);

			// Verify RA2 1.006 RevealByHeight (+3 levels: maxHeightDelta = 4 -> cellLevel < unitLevel + 4).
			var level3Cell = (PPos)(centerCell + new CVec(2, 0)).ToMPos(f.Map);
			var level4Cliff = (PPos)(centerCell + new CVec(0, 2)).ToMPos(f.Map);
			f.ProjectedHeight[(MPos)level3Cell] = 3;
			f.ProjectedHeight[(MPos)level4Cliff] = 4;

			// Unit at level 0 (Z = 0): sees level 3, blocked by level 4 cliff.
			var sightFromLevel0 = new HashSet<PPos>(Shroud.Ra2ProjectedCellsInRange(f.Map, new WPos(centerPos.X, centerPos.Y, 0), radiusCells: 5, maxHeightDelta: 4));
			Assert.That(sightFromLevel0.Contains(level3Cell), Is.True);
			Assert.That(sightFromLevel0.Contains(level4Cliff), Is.False);

			// Unit at level 1 (Z = 724): sees level 4 cliff (4 <= 1 + 3).
			var sightFromLevel1 = new HashSet<PPos>(Shroud.Ra2ProjectedCellsInRange(f.Map, new WPos(centerPos.X, centerPos.Y, 724), radiusCells: 5, maxHeightDelta: 4));
			Assert.That(sightFromLevel1.Contains(level4Cliff), Is.True);

			// Gap Generator (maxHeightDelta = -1): shrouds cliff top regardless of height.
			var gapFromLevel0 = new HashSet<PPos>(Shroud.Ra2ProjectedCellsInRange(f.Map, new WPos(centerPos.X, centerPos.Y, 0), radiusCells: 5, maxHeightDelta: -1));
			Assert.That(gapFromLevel0.Contains(level4Cliff), Is.True);
		}

		[Test]
		public void SuperweaponDetectedRadarAlertMatchesRa21006TableAndYellowPulse()
		{
			var f = new ShroudFixture(width: 40, height: 40, fogEnabled: false, ra2Behavior: true);
			Set(f.World, "<LocalPlayer>k__BackingField", f.Player);
			Set(f.Player, "World", f.World);

			var pingsInfo = new RadarPingsInfo();
			Set(pingsInfo, nameof(RadarPingsInfo.UseClassicCombatAlerts), true);
			var pings = new RadarPings(pingsInfo);

			var c1 = new MPos(10, 10).ToCPos(f.Map);
			var cNearby = new MPos(12, 10).ToCPos(f.Map);
			var cFar = new MPos(25, 25).ToCPos(f.Map);

			Assert.That(pings.TryAddCombatAlert(f.Player, f.Map.CenterOfCell(c1), CombatRadarAlert.SuperweaponDetected), Is.True);
			Assert.That(pings.TryAddCombatAlert(f.Player, f.Map.CenterOfCell(cNearby), CombatRadarAlert.SuperweaponDetected), Is.False,
				"SuperweaponDetected (type 0x0C) must suppress duplicate pings within 8 cells.");
			Assert.That(pings.TryAddCombatAlert(f.Player, f.Map.CenterOfCell(cFar), CombatRadarAlert.SuperweaponDetected), Is.True);
			Assert.That(pings.Pings.Count, Is.EqualTo(2));

			var ping = pings.Pings[0];
			Assert.That(ping.Duration, Is.EqualTo(400), "Classic RA2 radar ping duration is 400 frames.");
			Assert.That(ping.ToRadius, Is.EqualTo(8));
			Assert.That(ping.IsVisible(), Is.True);
			var visibleProp = typeof(RadarPing).GetProperty("IsCombatAlertVisible", InstanceFields);
			var colorProp = typeof(RadarPing).GetProperty("CombatColor", InstanceFields);
			Assert.That((bool)visibleProp.GetValue(ping), Is.True);
			Assert.That(pings.LastPingPosition, Is.EqualTo(f.Map.CenterOfCell(cFar)));

			// Verify yellow pulse (RGB 128..255, 128..255, 0 from classic RA2).
			var initialColor = (Color)colorProp.GetValue(ping);
			Assert.That(initialColor.R, Is.EqualTo(128));
			Assert.That(initialColor.G, Is.EqualTo(128));
			Assert.That(initialColor.B, Is.EqualTo(0));

			for (var i = 0; i < 10; i++)
				ping.Tick();

			var peakColor = (Color)colorProp.GetValue(ping);
			Assert.That(peakColor.R, Is.EqualTo(255));
			Assert.That(peakColor.G, Is.EqualTo(255));
			Assert.That(peakColor.B, Is.EqualTo(0));
		}
	}
}
