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
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Cnc.Activities;
using OpenRA.Mods.Cnc.Traits;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class Ra2ChronoshiftTest
	{
		static void SetField(object instance, string name, object value)
		{
			var type = instance.GetType();
			var backingName = $"<{name}>k__BackingField";
			while (type != null)
			{
				var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
					?? type.GetField(backingName, BindingFlags.Instance | BindingFlags.NonPublic);
				if (field != null)
				{
					field.SetValue(instance, value);
					return;
				}

				type = type.BaseType;
			}

			throw new MissingFieldException(instance.GetType().FullName, name);
		}

		sealed class StubTerrainInfo : ITerrainInfo
		{
			readonly TerrainTypeInfo[] types;
			readonly Dictionary<string, byte> byName;

			public StubTerrainInfo(params string[] names)
			{
				types = new TerrainTypeInfo[names.Length];
				byName = new Dictionary<string, byte>(names.Length);
				for (var i = 0; i < names.Length; i++)
				{
					var ti = (TerrainTypeInfo)RuntimeHelpers.GetUninitializedObject(typeof(TerrainTypeInfo));
					SetField(ti, "Type", names[i]);
					types[i] = ti;
					byName[names[i]] = (byte)i;
				}
			}

			public string Id => "TEST";
			public TerrainTypeInfo[] TerrainTypes => types;
			public TerrainTileInfo GetTerrainInfo(TerrainTile r) => null;
			public bool TryGetTerrainInfo(TerrainTile r, out TerrainTileInfo info) { info = null; return false; }
			public byte GetTerrainIndex(string type) => byName[type];
			public byte GetTerrainIndex(TerrainTile r) => 0;
			public TerrainTile DefaultTerrainTile => default;
			public Color[] HeightDebugColors => Array.Empty<Color>();
			public IEnumerable<Color> RestrictedPlayerColors => Array.Empty<Color>();
			public float MinHeightColorBrightness => 1f;
			public float MaxHeightColorBrightness => 1f;
		}

		sealed class StubPathFinder : IPathFinder
		{
			public Func<Locomotor, CPos, CPos, bool> Connectivity { get; set; } = (_, _, _) => true;

			public List<CPos> FindPathToTargetCell(Actor self, IEnumerable<CPos> sources, CPos target, BlockedByActor check,
				Func<CPos, int> customCost = null, Actor ignoreActor = null, bool laneBias = true) => new();

			public List<CPos> FindPathToTargetCells(Actor self, CPos source, IEnumerable<CPos> targets, BlockedByActor check,
				Func<CPos, int> customCost = null, Actor ignoreActor = null, bool laneBias = true) => new();

			public List<CPos> FindPathToTargetCellByPredicate(Actor self, IEnumerable<CPos> sources, Func<CPos, bool> targetPredicate,
				BlockedByActor check, Func<CPos, int> customCost = null, Actor ignoreActor = null, bool laneBias = true) => new();

			public bool PathExistsForLocomotor(Locomotor locomotor, CPos source, CPos target) => Connectivity(locomotor, source, target);
		}

		sealed class StubDamageModifier : IDamageModifier
		{
			readonly int modifier;
			public StubDamageModifier(int modifier) { this.modifier = modifier; }
			public int GetDamageModifier(Actor attacker, Damage damage) => modifier;
		}

		sealed class ChronoshiftFixture
		{
			public readonly World World;
			public readonly Map Map;
			public readonly ActorMap ActorMap;
			public readonly BuildingInfluence BuildingInfluence;
			public readonly StubPathFinder PathFinder;
			public readonly Locomotor TrackedLocomotor;
			public readonly Locomotor FootLocomotor;
			public readonly Locomotor NavalLocomotor;
			public readonly Locomotor LandingCraftLocomotor;
			public readonly Player OwnPlayer;
			public readonly Player AllyPlayer;
			public readonly Player EnemyPlayer;

			readonly Dictionary<string, byte> terrainByName = new();
			readonly CellLayer<short> cachedTerrain;
			readonly CellLayer<short> trackedCosts;
			readonly CellLayer<short> footCosts;
			readonly CellLayer<short> navalCosts;
			readonly CellLayer<short> lcraftCosts;
			uint nextActorId = 1;

			public ChronoshiftFixture(int size = 24)
			{
				var terrainNames = new[] { "Clear", "Water", "Cliff", "Impassable", "Road", "Bridge", "Beach" };
				for (var i = 0; i < terrainNames.Length; i++)
					terrainByName[terrainNames[i]] = (byte)i;

				var terrainInfo = new StubTerrainInfo(terrainNames);
				var rules = (Ruleset)RuntimeHelpers.GetUninitializedObject(typeof(Ruleset));
				SetField(rules, "TerrainInfo", terrainInfo);

				var grid = (MapGrid)RuntimeHelpers.GetUninitializedObject(typeof(MapGrid));
				SetField(grid, "Type", MapGridType.Rectangular);
				SetField(grid, "MaximumTerrainHeight", (byte)8);
				SetField(grid, "MaximumTileSearchRange", 50);
				SetField(grid, "DefaultSubCell", (SubCell)2);
				var rampElemType = typeof(MapGrid).GetProperty("Ramps").PropertyType.GetElementType();
				var rampsArr = Array.CreateInstance(rampElemType, 1);
				rampsArr.SetValue(RuntimeHelpers.GetUninitializedObject(rampElemType), 0);
				SetField(grid, "Ramps", rampsArr);
				SetField(grid, "SubCellOffsets", new[]
				{
					WVec.Zero,
					new WVec(-256, -256, 0),
					new WVec(0, 0, 0),
					new WVec(256, -256, 0),
					new WVec(-256, 256, 0),
					new WVec(256, 256, 0),
				});

				Map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
				SetField(Map, "Grid", grid);
				SetField(Map, "Rules", rules);
				SetField(Map, "<MapSize>k__BackingField", new int2(size, size));
				SetField(Map, "Bounds", new Rectangle(0, 0, size, size));
				SetField(Map, "projectionSafeBounds", Map.Bounds);
				SetField(Map, "<Height>k__BackingField", new CellLayer<byte>(MapGridType.Rectangular, new Size(size, size)));
				SetField(Map, "<Ramp>k__BackingField", new CellLayer<byte>(MapGridType.Rectangular, new Size(size, size)));
				SetField(Map, "<CustomTerrain>k__BackingField", new CellLayer<byte>(MapGridType.Rectangular, new Size(size, size)));
				Map.CustomTerrain.Clear(terrainByName["Clear"]);
				cachedTerrain = new CellLayer<short>(MapGridType.Rectangular, new Size(size, size));
				cachedTerrain.Clear(terrainByName["Clear"]);
				SetField(Map, "cachedTerrainIndexes", cachedTerrain);
				var cellProjection = new CellLayer<PPos[]>(MapGridType.Rectangular, new Size(size, size));
				SetField(Map, "cellProjection", cellProjection);

				World = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
				SetField(World, "Map", Map);
				SetField(World, "WorldTick", 0);
				var traitDictField = typeof(World).GetField("TraitDict", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				traitDictField.SetValue(World, Activator.CreateInstance(traitDictField.FieldType, true));
				SetField(World, "frameEndActions", new Queue<Action<World>>());
				SetField(World, "effects", new List<OpenRA.Effects.IEffect>());

				var screenMap = (ScreenMap)RuntimeHelpers.GetUninitializedObject(typeof(ScreenMap));
				SetField(screenMap, "addOrUpdateActors", new HashSet<Actor>());
				SetField(screenMap, "removeActors", new HashSet<Actor>());
				SetField(World, "ScreenMap", screenMap);

				ActorMap = (ActorMap)RuntimeHelpers.GetUninitializedObject(typeof(ActorMap));
				SetField(ActorMap, "map", Map);
				SetField(ActorMap, "addActorPosition", new HashSet<Actor>());
				SetField(ActorMap, "removeActorPosition", new HashSet<Actor>());
				var influenceField = typeof(ActorMap).GetField("influence", BindingFlags.Instance | BindingFlags.NonPublic);
				var influenceLayer = Activator.CreateInstance(influenceField.FieldType.GetElementType(), Map);
				var influenceArr = Array.CreateInstance(influenceField.FieldType.GetElementType(), 1);
				influenceArr.SetValue(influenceLayer, 0);
				influenceField.SetValue(ActorMap, influenceArr);
				ActorMap.CustomMovementLayers = new ICustomMovementLayer[] { null };
				var cellTriggerField = typeof(ActorMap).GetField("cellTriggerInfluence", BindingFlags.Instance | BindingFlags.NonPublic);
				cellTriggerField.SetValue(ActorMap, Activator.CreateInstance(cellTriggerField.FieldType));
				SetField(World, "ActorMap", ActorMap);

				BuildingInfluence = new BuildingInfluence(World);
				PathFinder = new StubPathFinder();

				(TrackedLocomotor, trackedCosts) = CreateLocomotor("tracked", sharesCell: false, defaultCost: 100);
				(FootLocomotor, footCosts) = CreateLocomotor("foot", sharesCell: true, defaultCost: 100);
				(NavalLocomotor, navalCosts) = CreateLocomotor("naval", sharesCell: false, defaultCost: PathGraph.MovementCostForUnreachableCell);
				(LandingCraftLocomotor, lcraftCosts) = CreateLocomotor("lcraft", sharesCell: false, defaultCost: 100);

				var worldActor = CreateBareActor("world", null);
				SetField(World, "WorldActor", worldActor);
				worldActor.AddTrait(ActorMap);
				worldActor.AddTrait(BuildingInfluence);
				worldActor.AddTrait(PathFinder);
				worldActor.AddTrait(TrackedLocomotor);
				worldActor.AddTrait(FootLocomotor);
				worldActor.AddTrait(NavalLocomotor);
				worldActor.AddTrait(LandingCraftLocomotor);

				OwnPlayer = CreatePlayer("Allies");
				AllyPlayer = CreatePlayer("Ally");
				EnemyPlayer = CreatePlayer("Soviets");
			}

			public void SetWorldTick(int tick)
			{
				SetField(World, "WorldTick", tick);
			}

			public void SetTerrain(CPos cell, string terrainType)
			{
				var idx = terrainByName[terrainType];
				Map.CustomTerrain[cell] = idx;
				cachedTerrain[cell] = idx;

				var unreachable = PathGraph.MovementCostForUnreachableCell;
				trackedCosts[cell] = terrainType is "Clear" or "Road" or "Bridge" or "Beach" ? (short)100 : unreachable;
				footCosts[cell] = terrainType is "Clear" or "Road" or "Bridge" ? (short)100 : unreachable;
				navalCosts[cell] = terrainType == "Water" ? (short)100 : unreachable;
				lcraftCosts[cell] = terrainType is "Clear" or "Road" or "Beach" or "Water" ? (short)100 : unreachable;
			}

			Player CreatePlayer(string name)
			{
				var p = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
				SetField(p, "InternalName", name);
				SetField(p, "World", World);
				var playerActor = CreateBareActor("player", p);
				SetField(p, "PlayerActor", playerActor);
				return p;
			}

			(Locomotor Locomotor, CellLayer<short> Costs) CreateLocomotor(string name, bool sharesCell, short defaultCost)
			{
				var info = new LocomotorInfo();
				SetField(info, "Name", name);
				SetField(info, "SharesCell", sharesCell);

				var loco = (Locomotor)RuntimeHelpers.GetUninitializedObject(typeof(Locomotor));
				SetField(loco, "world", World);
				SetField(loco, "Info", info);
				SetField(loco, "sharesCell", sharesCell);
				var costs = new CellLayer<short>(Map);
				costs.Clear(defaultCost);
				SetField(loco, "cellsCost", new[] { costs });
				return (loco, costs);
			}

			Actor CreateBareActor(string name, Player owner)
			{
				var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
				var actorInfo = (ActorInfo)RuntimeHelpers.GetUninitializedObject(typeof(ActorInfo));
				SetField(actorInfo, "Name", name);
				SetField(actorInfo, "traits", new TypeDictionary());

				SetField(actor, "Info", actorInfo);
				SetField(actor, "World", World);
				SetField(actor, "ActorID", nextActorId++);
				SetField(actor, "<Owner>k__BackingField", owner);
				SetField(actor, "<IsInWorld>k__BackingField", true);
				var csField = typeof(Actor).GetField("conditionStates", BindingFlags.Instance | BindingFlags.NonPublic);
				csField.SetValue(actor, Activator.CreateInstance(csField.FieldType));
				SetField(actor, "conditionTokens", new Dictionary<int, string>());
				var cache = new Dictionary<string, int>();
				SetField(actor, "conditionCache", cache);
				SetField(actor, "readOnlyConditionCache", cache);
				SetField(actor, "nextConditionToken", 1);
				SetField(actor, "created", true);
				return actor;
			}

			public Actor AddMobileUnit(
				string name,
				Player owner,
				CPos cell,
				Locomotor locomotor,
				SubCell subCell = SubCell.FullCell,
				bool explodeInstead = false,
				bool isNaval = false,
				bool drowns = true,
				bool ironCurtained = false,
				int hp = 300)
			{
				var actor = CreateBareActor(name, owner);

				var healthInfo = new HealthInfo();
				SetField(healthInfo, "HP", hp);
				var health = (Health)RuntimeHelpers.GetUninitializedObject(typeof(Health));
				SetField(health, "Info", healthInfo);
				SetField(health, "hp", hp);
				SetField(health, "<MaxHP>k__BackingField", hp);
				SetField(health, "DisplayHP", hp);
				SetField(health, "RemoveOnDeath", false);
				SetField(health, "notifyDamage", Array.Empty<INotifyDamage>());
				SetField(health, "notifyDamagePlayer", Array.Empty<INotifyDamage>());
				SetField(health, "notifyDamageStateChanged", Array.Empty<INotifyDamageStateChanged>());
				SetField(health, "damageModifiers", ironCurtained ? new IDamageModifier[] { new StubDamageModifier(0) } : Array.Empty<IDamageModifier>());
				SetField(health, "damageModifiersPlayer", Array.Empty<IDamageModifier>());
				SetField(health, "notifyKilled", Array.Empty<INotifyKilled>());
				SetField(health, "notifyKilledPlayer", Array.Empty<INotifyKilled>());
				SetField(actor, "health", health);
				actor.AddTrait(health);

				var mobileInfo = new MobileInfo();
				SetField(mobileInfo, "Locomotor", locomotor.Info.Name);
				SetField(mobileInfo, "<LocomotorInfo>k__BackingField", locomotor.Info);
				SetField(mobileInfo, "locomotor", locomotor);
				SetField(mobileInfo, "TerrainOrientationAdjustmentMargin", new WDist(-1));

				var mobile = (Mobile)RuntimeHelpers.GetUninitializedObject(typeof(Mobile));
				SetField(mobile, "Info", mobileInfo);
				SetField(mobile, "self", actor);
				SetField(mobile, "Locomotor", locomotor);
				SetField(mobile, "FromCell", cell);
				SetField(mobile, "ToCell", cell);
				SetField(mobile, "FromSubCell", subCell);
				SetField(mobile, "ToSubCell", subCell);
				SetField(mobile, "<CenterPosition>k__BackingField", Map.CenterOfCell(cell));
				SetField(mobile, "notifyCenterPositionChanged", Array.Empty<INotifyCenterPositionChanged>());
				SetField(mobile, "notifyFinishedMoving", Array.Empty<INotifyFinishedMoving>());
				SetField(mobile, "notifyMoving", Array.Empty<INotifyMoving>());
				SetField(actor, "<OccupiesSpace>k__BackingField", mobile);
				actor.AddTrait(mobile);

				var csInfo = new ChronoshiftableInfo();
				SetField(csInfo, "ExplodeInstead", explodeInstead);
				SetField(csInfo, "ReturnToOrigin", false);
				SetField(csInfo, "TeleportDelay", 0);
				var cs = new TestChronoshiftable(actor, csInfo, isNaval, drowns);
				actor.AddTrait(cs);

				ActorMap.AddInfluence(actor, mobile);

				if (ironCurtained)
					actor.GrantCondition("invulnerability");

				return actor;
			}

			public Actor AddBuilding(string name, Player owner, CPos topLeft, int width = 1, int height = 1, bool passableOnly = false, int hp = 1000)
			{
				var actor = CreateBareActor(name, owner);

				var healthInfo = new HealthInfo();
				SetField(healthInfo, "HP", hp);
				var health = (Health)RuntimeHelpers.GetUninitializedObject(typeof(Health));
				SetField(health, "Info", healthInfo);
				SetField(health, "hp", hp);
				SetField(health, "<MaxHP>k__BackingField", hp);
				SetField(health, "DisplayHP", hp);
				SetField(health, "RemoveOnDeath", false);
				SetField(health, "notifyDamage", Array.Empty<INotifyDamage>());
				SetField(health, "notifyDamagePlayer", Array.Empty<INotifyDamage>());
				SetField(health, "notifyDamageStateChanged", Array.Empty<INotifyDamageStateChanged>());
				SetField(health, "damageModifiers", Array.Empty<IDamageModifier>());
				SetField(health, "damageModifiersPlayer", Array.Empty<IDamageModifier>());
				SetField(health, "notifyKilled", Array.Empty<INotifyKilled>());
				SetField(health, "notifyKilledPlayer", Array.Empty<INotifyKilled>());
				SetField(actor, "health", health);
				actor.AddTrait(health);

				var bInfo = new BuildingInfo();
				SetField(bInfo, "Dimensions", new CVec(width, height));
				var fp = new Dictionary<CVec, FootprintCellType>();
				var occupied = new List<(CPos, SubCell)>();
				var tiles = new List<CPos>();
				for (var y = 0; y < height; y++)
				{
					for (var x = 0; x < width; x++)
					{
						var c = topLeft + new CVec(x, y);
						fp[new CVec(x, y)] = passableOnly ? FootprintCellType.OccupiedPassable : FootprintCellType.Occupied;
						tiles.Add(c);
						if (!passableOnly)
							occupied.Add((c, SubCell.FullCell));
					}
				}

				SetField(bInfo, "Footprint", fp);

				var building = (Building)RuntimeHelpers.GetUninitializedObject(typeof(Building));
				SetField(building, "Info", bInfo);
				SetField(building, "self", actor);
				SetField(building, "topLeft", topLeft);
				SetField(building, "influence", BuildingInfluence);
				SetField(building, "occupiedCells", occupied.ToArray());
				SetField(building, "<CenterPosition>k__BackingField", Map.CenterOfCell(topLeft));
				SetField(actor, "<OccupiesSpace>k__BackingField", building);
				actor.AddTrait(building);

				if (!passableOnly)
					ActorMap.AddInfluence(actor, building);

				typeof(BuildingInfluence).GetMethod("AddInfluence", BindingFlags.Instance | BindingFlags.NonPublic)
					.Invoke(BuildingInfluence, new object[] { actor, tiles });
				return actor;
			}

			public Actor AddChronosphere(Player owner, CPos location)
			{
				return AddBuilding("gacsph", owner, location);
			}

			public static void RunRa2Teleport(Actor chronosphere, Actor unit, CPos destCell, HashSet<Actor> warpingOutActors = null, HashSet<CPos> claimedDestinations = null)
			{
				var cs = unit.Trait<TestChronoshiftable>();
				var teleport = new Teleport(chronosphere, destCell, null, false, false, null, false, false, default)
				{
					UseRa2DestinationRules = true,
					SourceCell = unit.Location,
					WarpingOutActors = warpingOutActors,
					ClaimedDestinations = claimedDestinations,
					IsNaval = cs.TestIsNaval,
					Drowns = cs.TestDrowns
				};

				for (var i = 0; i < 4 && !teleport.Tick(unit); i++) { }
			}

			public void FlushFrameEndTasks()
			{
				var queue = (Queue<Action<World>>)typeof(World).GetField("frameEndActions", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(World);
				while (queue.Count > 0)
					queue.Dequeue()(World);
			}
		}

		sealed class TestChronoshiftable : Chronoshiftable
		{
			public readonly bool TestIsNaval;
			public readonly bool TestDrowns;

			public TestChronoshiftable(Actor self, ChronoshiftableInfo info, bool isNaval, bool drowns)
				: base(CreateInit(self), info)
			{
				TestIsNaval = isNaval;
				TestDrowns = drowns;
				SetField(this, "iPositionable", self.OccupiesSpace as IPositionable);
			}

			static ActorInitializer CreateInit(Actor self)
			{
				var init = (ActorInitializer)RuntimeHelpers.GetUninitializedObject(typeof(ActorInitializer));
				SetField(init, "Self", self);
				SetField(init, "Dict", new TypeDictionary());
				return init;
			}

			protected override bool IsNavalUnit => TestIsNaval;
			protected override bool DrownsInWater => TestDrowns;
		}

		[Test]
		public void SourceActorsFollowExactRa2NineCellOffsetOrder()
		{
			var fx = new ChronoshiftFixture(20);
			var center = new CPos(10, 10);
			var expected = new List<Actor>();

			// Place 9 tanks at every cell of the 3x3 in RA2 offset order.
			foreach (var off in Ra2ChronoshiftLogic.ChronosphereOffsets)
				expected.Add(fx.AddMobileUnit($"tank_{off.X}_{off.Y}", fx.OwnPlayer, center + off, fx.TrackedLocomotor));

			// Also place a building inside the 3x3; it must be excluded.
			fx.AddBuilding("gapowr", fx.OwnPlayer, center + new CVec(1, 0), passableOnly: true);

			// Also place an airborne (parachuting) vehicle inside the 3x3; it must be excluded.
			var airborne = fx.AddMobileUnit("para_tank", fx.OwnPlayer, center + new CVec(-1, 0), fx.TrackedLocomotor);
			airborne.GrantCondition("parachute");

			var found = Ra2ChronoshiftLogic.GetSourceActorsInRa2Order(fx.World, center);
			Assert.That(found, Is.EqualTo(expected));
		}

		[TestCase("Own")]
		[TestCase("Ally")]
		[TestCase("Enemy")]
		public void TankOnBuildingRelocatesToNearestFreeCellWithoutDamagingBuilding(string relation)
		{
			var fx = new ChronoshiftFixture(24);
			fx.SetWorldTick(0);
			var buildingOwner = relation == "Own" ? fx.OwnPlayer : relation == "Ally" ? fx.AllyPlayer : fx.EnemyPlayer;

			var chrono = fx.AddChronosphere(fx.OwnPlayer, new CPos(2, 2));
			var tank = fx.AddMobileUnit("mtnk", fx.OwnPlayer, new CPos(5, 5), fx.TrackedLocomotor);
			var building = fx.AddBuilding("gapowr", buildingOwner, new CPos(14, 14), width: 1, height: 1, hp: 750);

			ChronoshiftFixture.RunRa2Teleport(chrono, tank, new CPos(14, 14));

			// Building must remain completely undamaged; tank must survive on an adjacent ring-1 free cell.
			Assert.That(building.IsDead, Is.False);
			Assert.That(building.Trait<Health>().HP, Is.EqualTo(750));
			Assert.That(tank.IsDead, Is.False);
			Assert.That(tank.Location, Is.Not.EqualTo(new CPos(14, 14)));
			Assert.That(Math.Max(Math.Abs(tank.Location.X - 14), Math.Abs(tank.Location.Y - 14)), Is.EqualTo(1));

			// Ring-1 candidate #0 at WorldTick=0 is top edge dx=-1: (13, 13).
			Assert.That(tank.Location, Is.EqualTo(new CPos(13, 13)));
		}

		[Test]
		public void TankOnPassableServiceDepotCellAlsoRelocatesViaBuildingInfluence()
		{
			var fx = new ChronoshiftFixture(24);
			fx.SetWorldTick(0);
			var chrono = fx.AddChronosphere(fx.OwnPlayer, new CPos(2, 2));
			var tank = fx.AddMobileUnit("mtnk", fx.OwnPlayer, new CPos(5, 5), fx.TrackedLocomotor);
			var depot = fx.AddBuilding("gadept", fx.EnemyPlayer, new CPos(14, 14), width: 1, height: 1, passableOnly: true, hp: 1200);

			ChronoshiftFixture.RunRa2Teleport(chrono, tank, new CPos(14, 14));

			Assert.That(depot.IsDead, Is.False);
			Assert.That(depot.Trait<Health>().HP, Is.EqualTo(1200));
			Assert.That(tank.IsDead, Is.False);
			Assert.That(tank.Location, Is.EqualTo(new CPos(13, 13)));
		}

		[Test]
		public void NearbyLocationSelectionIsDeterministicByWorldTickAndRingOrder()
		{
			var fx = new ChronoshiftFixture(24);
			var tank = fx.AddMobileUnit("mtnk", fx.OwnPlayer, new CPos(5, 5), fx.TrackedLocomotor);
			fx.AddBuilding("gapowr", fx.EnemyPlayer, new CPos(14, 14));

			// Exact RA2 Nearby_Location ring-1 order around (14,14):
			// dx=-1: (13,13), (13,15); dx=0: (14,13), (14,15); dx=1: (15,13), (15,15); dy=0: (13,14), (15,14).
			var expectedRing1 = new[]
			{
				new CPos(13, 13), new CPos(13, 15),
				new CPos(14, 13), new CPos(14, 15),
				new CPos(15, 13), new CPos(15, 15),
				new CPos(13, 14), new CPos(15, 14),
			};

			for (var tick = 0; tick < expectedRing1.Length; tick++)
			{
				fx.SetWorldTick(tick);
				var picked = Ra2ChronoshiftLogic.FindNearbyLocation(fx.World, tank, tank.Location, new CPos(14, 14), null);
				Assert.That(picked, Is.EqualTo(expectedRing1[tick]), $"WorldTick={tick} must select deterministic candidate index {tick}");
			}
		}

		[Test]
		public void TankOnBuildingInDisconnectedZoneWithinRadius32RelocatesToSourceZone()
		{
			var fx = new ChronoshiftFixture(24);

			// Separate island: source at X < 10 cannot reach destination island at X >= 10,
			// but Island A is within Nearby_Location's 32-cell search radius (distance 9 from X=18).
			fx.PathFinder.Connectivity = (_, src, dst) => (src.X < 10) == (dst.X < 10);

			var chrono = fx.AddChronosphere(fx.OwnPlayer, new CPos(2, 2));
			var tank = fx.AddMobileUnit("mtnk", fx.OwnPlayer, new CPos(4, 4), fx.TrackedLocomotor);
			var building = fx.AddBuilding("gacnst", fx.EnemyPlayer, new CPos(18, 18), hp: 1000);

			ChronoshiftFixture.RunRa2Teleport(chrono, tank, new CPos(18, 18));

			Assert.That(building.IsDead, Is.False);
			Assert.That(building.Trait<Health>().HP, Is.EqualTo(1000));
			Assert.That(tank.IsDead, Is.False);
			Assert.That(tank.Location.X, Is.EqualTo(9), "Relocated cell must match source cell's zone (X < 10)");
		}

		[Test]
		public void TankOnBuildingInDisconnectedZoneBeyondRadius32DiesWithoutDamagingBuilding()
		{
			var fx = new ChronoshiftFixture(64);

			// Separate island: source zone X < 10 is 41 cells away from building at (50, 50) (> NearbyLocationMaxRadius=32).
			fx.PathFinder.Connectivity = (_, src, dst) => (src.X < 10) == (dst.X < 10);

			var chrono = fx.AddChronosphere(fx.OwnPlayer, new CPos(2, 2));
			var tank = fx.AddMobileUnit("mtnk", fx.OwnPlayer, new CPos(4, 4), fx.TrackedLocomotor);
			var building = fx.AddBuilding("gacnst", fx.EnemyPlayer, new CPos(50, 50), hp: 1000);

			ChronoshiftFixture.RunRa2Teleport(chrono, tank, new CPos(50, 50));

			Assert.That(building.IsDead, Is.False);
			Assert.That(building.Trait<Health>().HP, Is.EqualTo(1000));
			Assert.That(tank.IsDead, Is.True);
		}

		[Test]
		public void ShroudedAndFoggedInBoundsDestinationsAreAcceptedWhileOutOfBoundsAreRejected()
		{
			var fx = new ChronoshiftFixture(24);
			var chrono = fx.AddChronosphere(fx.OwnPlayer, new CPos(2, 2));

			// Verify shrouded/fogged targeting via ChronoshiftPower's SelectDestination.IsValidTarget
			// (UseRa2DestinationRules = true checks ContainsPlayableCell only, matching classic RA2).
			var powerInfo = new ChronoshiftPowerInfo();
			SetField(powerInfo, "Footprint", "xxx xxx xxx");
			SetField(powerInfo, "Dimensions", new CVec(3, 3));
			SetField(powerInfo, "UseRa2DestinationRules", true);
			var power = (ChronoshiftPower)RuntimeHelpers.GetUninitializedObject(typeof(ChronoshiftPower));
			SetField(power, "Self", chrono);
			SetField(power, "Info", powerInfo);

			var manager = (SupportPowerManager)RuntimeHelpers.GetUninitializedObject(typeof(SupportPowerManager));
			SetField(manager, "Self", chrono);

			var selectDestType = typeof(ChronoshiftPower).GetNestedType("SelectDestination", BindingFlags.NonPublic);
			var selectDest = RuntimeHelpers.GetUninitializedObject(selectDestType);
			SetField(selectDest, "power", power);
			SetField(selectDest, "manager", manager);
			SetField(selectDest, "sourceLocation", new CPos(5, 5));

			var isValidTarget = selectDestType.GetMethod("IsValidTarget", BindingFlags.Instance | BindingFlags.NonPublic);

			// Unexplored / shrouded / empty-source in-bounds cell is valid in RA2 1.006.
			Assert.That((bool)isValidTarget.Invoke(selectDest, new object[] { new CPos(20, 20) }), Is.True);

			// Outside playable map bounds is rejected.
			Assert.That((bool)isValidTarget.Invoke(selectDest, new object[] { new CPos(24, 20) }), Is.False);
			Assert.That((bool)isValidTarget.Invoke(selectDest, new object[] { new CPos(-1, 5) }), Is.False);
		}

		[TestCase("Own", false, false)]
		[TestCase("Ally", false, false)]
		[TestCase("Enemy", false, false)]
		[TestCase("Own", true, false)]
		[TestCase("Enemy", true, false)]
		[TestCase("Enemy", false, true)]
		public void TankOnVehicleOrInfantryTelefragsOccupantAndArrivingTankSurvives(string relation, bool occupantIsInfantry, bool occupantIronCurtained)
		{
			var fx = new ChronoshiftFixture(24);
			var occOwner = relation == "Own" ? fx.OwnPlayer : relation == "Ally" ? fx.AllyPlayer : fx.EnemyPlayer;

			var chrono = fx.AddChronosphere(fx.OwnPlayer, new CPos(2, 2));
			var arrivingTank = fx.AddMobileUnit("mtnk", fx.OwnPlayer, new CPos(5, 5), fx.TrackedLocomotor);
			var occupant = fx.AddMobileUnit(
				occupantIsInfantry ? "e1" : "htnk",
				occOwner,
				new CPos(14, 14),
				occupantIsInfantry ? fx.FootLocomotor : fx.TrackedLocomotor,
				subCell: occupantIsInfantry ? (SubCell)2 : SubCell.FullCell,
				ironCurtained: occupantIronCurtained);

			ChronoshiftFixture.RunRa2Teleport(chrono, arrivingTank, new CPos(14, 14));

			Assert.That(occupant.IsDead, Is.True, "Occupant must be telefragged (even if own, allied, or Iron-Curtained)");
			Assert.That(arrivingTank.IsDead, Is.False, "Arriving tank must survive telefrag");
			Assert.That(arrivingTank.Location, Is.EqualTo(new CPos(14, 14)));
		}

		[Test]
		public void TankOnWaterDrownsAndDiesAtWaterCell()
		{
			var fx = new ChronoshiftFixture(24);
			var waterCell = new CPos(14, 14);
			fx.SetTerrain(waterCell, "Water");

			var chrono = fx.AddChronosphere(fx.OwnPlayer, new CPos(2, 2));
			var tank = fx.AddMobileUnit("mtnk", fx.OwnPlayer, new CPos(5, 5), fx.TrackedLocomotor, isNaval: false, drowns: true);

			Assert.That(Ra2ChronoshiftLogic.EvaluateArrival(fx.World, tank, waterCell, isNaval: false, drowns: true),
				Is.EqualTo(Ra2ChronoshiftArrivalOutcome.Drown));

			ChronoshiftFixture.RunRa2Teleport(chrono, tank, waterCell);

			// Tank must NOT be rescued to adjacent land; it must arrive at the water cell and die.
			Assert.That(tank.Location, Is.EqualTo(waterCell));
			Assert.That(tank.IsDead, Is.True);
		}

		[Test]
		public void NavalShipOnLandDiesWhileAmphibiousSurvivesWaterAndLand()
		{
			var fx = new ChronoshiftFixture(24);
			var waterSource = new CPos(5, 5);
			var waterDest = new CPos(14, 14);
			var landDest = new CPos(16, 16);
			var roadDest = new CPos(18, 18);
			fx.SetTerrain(waterSource, "Water");
			fx.SetTerrain(waterDest, "Water");
			fx.SetTerrain(landDest, "Clear");
			fx.SetTerrain(roadDest, "Road");

			var chrono = fx.AddChronosphere(fx.OwnPlayer, new CPos(2, 2));

			// Pure naval ship onto land -> dies at land cell (not rescued back to water).
			var destroyer = fx.AddMobileUnit("dest", fx.OwnPlayer, waterSource, fx.NavalLocomotor, isNaval: true, drowns: false);
			ChronoshiftFixture.RunRa2Teleport(chrono, destroyer, landDest);
			Assert.That(destroyer.Location, Is.EqualTo(landDest));
			Assert.That(destroyer.IsDead, Is.True);

			// Amphibious transport onto Clear land -> survives; onto Water -> survives; onto Road (Naval=yes quirk) -> dies.
			var lcrf = fx.AddMobileUnit("lcrf", fx.OwnPlayer, waterSource, fx.LandingCraftLocomotor, isNaval: true, drowns: false);
			ChronoshiftFixture.RunRa2Teleport(chrono, lcrf, landDest);
			Assert.That(lcrf.IsDead, Is.False);
			Assert.That(lcrf.Location, Is.EqualTo(landDest));

			ChronoshiftFixture.RunRa2Teleport(chrono, lcrf, waterDest);
			Assert.That(lcrf.IsDead, Is.False);
			Assert.That(lcrf.Location, Is.EqualTo(waterDest));

			ChronoshiftFixture.RunRa2Teleport(chrono, lcrf, roadDest);
			Assert.That(lcrf.IsDead, Is.True);
		}

		[TestCase("Cliff")]
		[TestCase("Impassable")]
		public void TankOnCliffOrImpassableDiesAtDestinationWithoutRelocating(string terrainType)
		{
			var fx = new ChronoshiftFixture(24);
			var cliffCell = new CPos(14, 14);
			fx.SetTerrain(cliffCell, terrainType);

			var chrono = fx.AddChronosphere(fx.OwnPlayer, new CPos(2, 2));
			var tank = fx.AddMobileUnit("mtnk", fx.OwnPlayer, new CPos(5, 5), fx.TrackedLocomotor);

			Assert.That(Ra2ChronoshiftLogic.EvaluateArrival(fx.World, tank, cliffCell, isNaval: false, drowns: true),
				Is.EqualTo(Ra2ChronoshiftArrivalOutcome.Kill));

			ChronoshiftFixture.RunRa2Teleport(chrono, tank, cliffCell);

			// Must NOT relocate to surrounding clear tiles — dies directly at the cliff/impassable cell.
			Assert.That(tank.Location, Is.EqualTo(cliffCell));
			Assert.That(tank.IsDead, Is.True);
		}

		[Test]
		public void MapEdgeOutOfBoundsDestinationKillsUnitSafelyWithoutCrashing()
		{
			var fx = new ChronoshiftFixture(24);
			var chrono = fx.AddChronosphere(fx.OwnPlayer, new CPos(2, 2));
			var tank = fx.AddMobileUnit("mtnk", fx.OwnPlayer, new CPos(5, 5), fx.TrackedLocomotor);

			var outOfBounds = new CPos(24, 24);
			Assert.That(fx.Map.ContainsPlayableCell(outOfBounds), Is.False);

			Assert.DoesNotThrow(() => ChronoshiftFixture.RunRa2Teleport(chrono, tank, outOfBounds));
			Assert.That(tank.IsDead, Is.True);
		}

		[Test]
		public void TeleporterInfantryCoexistsOnDifferentSubCellAndTelefragsSameSubCell()
		{
			var fx = new ChronoshiftFixture(24);
			var chrono = fx.AddChronosphere(fx.OwnPlayer, new CPos(2, 2));

			var cleg1 = fx.AddMobileUnit("cleg", fx.OwnPlayer, new CPos(5, 5), fx.FootLocomotor, subCell: (SubCell)1);
			var occupantDifferent = fx.AddMobileUnit("e1", fx.EnemyPlayer, new CPos(14, 14), fx.FootLocomotor, subCell: (SubCell)3);

			ChronoshiftFixture.RunRa2Teleport(chrono, cleg1, new CPos(14, 14));

			Assert.That(cleg1.IsDead, Is.False);
			Assert.That(cleg1.Location, Is.EqualTo(new CPos(14, 14)));
			Assert.That(cleg1.Trait<Mobile>().FromSubCell, Is.EqualTo((SubCell)1));
			Assert.That(occupantDifferent.IsDead, Is.False, "Different subcell infantry must coexist");

			// Second CLEG arriving on exact same subcell (3) telefrags occupantDifferent.
			var cleg2 = fx.AddMobileUnit("cleg", fx.OwnPlayer, new CPos(6, 5), fx.FootLocomotor, subCell: (SubCell)3);
			ChronoshiftFixture.RunRa2Teleport(chrono, cleg2, new CPos(14, 14));

			Assert.That(cleg2.IsDead, Is.False);
			Assert.That(occupantDifferent.IsDead, Is.True, "Exact same subcell infantry must be telefragged");
			Assert.That(cleg1.IsDead, Is.False, "Other subcell infantry must remain unharmed");
		}

		[Test]
		public void OrganicInfantryUnderIronCurtainStillDiesWhileIronCurtainedTankIsIgnored()
		{
			var fx = new ChronoshiftFixture(24);
			var chrono = fx.AddChronosphere(fx.OwnPlayer, new CPos(2, 2));

			var gi = fx.AddMobileUnit("e1", fx.EnemyPlayer, new CPos(5, 5), fx.FootLocomotor, subCell: (SubCell)2, explodeInstead: true, ironCurtained: true);
			var tank = fx.AddMobileUnit("htnk", fx.EnemyPlayer, new CPos(6, 5), fx.TrackedLocomotor, explodeInstead: false, ironCurtained: true);

			var giCs = gi.Trait<TestChronoshiftable>();
			var tankCs = tank.Trait<TestChronoshiftable>();

			// RA2 rules: organic ExplodeInstead bypasses Iron Curtain (IgnoreDefenses=1).
			Assert.That(giCs.Teleport(gi, new CPos(14, 14), 0, false, chrono, null, useRa2DestinationRules: true), Is.True);
			fx.FlushFrameEndTasks();
			Assert.That(gi.IsDead, Is.True, "Iron-Curtained organic infantry must still die to Chronosphere");

			// RA2 rules: non-organic Iron-Curtained tank is skipped by Chronosphere.
			Assert.That(tankCs.Teleport(tank, new CPos(15, 14), 0, false, chrono, null, useRa2DestinationRules: true), Is.False);
			Assert.That(tank.IsDead, Is.False);
			Assert.That(tank.Location, Is.EqualTo(new CPos(6, 5)));
		}

		[Test]
		public void SimultaneousOverlappingChronoshiftBatchDoesNotSelfTelefrag()
		{
			var fx = new ChronoshiftFixture(24);
			var chrono = fx.AddChronosphere(fx.OwnPlayer, new CPos(2, 2));

			var tankA = fx.AddMobileUnit("mtnk_a", fx.OwnPlayer, new CPos(5, 5), fx.TrackedLocomotor);
			var tankB = fx.AddMobileUnit("mtnk_b", fx.OwnPlayer, new CPos(6, 5), fx.TrackedLocomotor);
			var warpingOut = new HashSet<Actor> { tankA, tankB };

			// Shift both right by +1: tankA -> (6,5) (currently occupied by tankB!), tankB -> (7,5).
			ChronoshiftFixture.RunRa2Teleport(chrono, tankA, new CPos(6, 5), warpingOut);
			ChronoshiftFixture.RunRa2Teleport(chrono, tankB, new CPos(7, 5), warpingOut);

			Assert.That(tankA.IsDead, Is.False);
			Assert.That(tankB.IsDead, Is.False);
			Assert.That(tankA.Location, Is.EqualTo(new CPos(6, 5)));
			Assert.That(tankB.Location, Is.EqualTo(new CPos(7, 5)));
		}

		[Test]
		public void AlreadyPhasingUnitIsSkippedByChronosphere()
		{
			var fx = new ChronoshiftFixture(24);
			var chrono = fx.AddChronosphere(fx.OwnPlayer, new CPos(2, 2));
			var cleg = fx.AddMobileUnit("cleg", fx.OwnPlayer, new CPos(5, 5), fx.FootLocomotor, subCell: (SubCell)2);
			cleg.GrantCondition("chronodisable");

			var cs = cleg.Trait<TestChronoshiftable>();
			Assert.That(cs.IsWarpingOrPhasing(cleg), Is.True);
			Assert.That(cs.Teleport(cleg, new CPos(14, 14), 0, false, chrono, null, useRa2DestinationRules: true), Is.False);
		}

		[Test]
		public void Ra2RulesYamlMatchesOriginal1006ChronosphereConfig()
		{
			// Locate mods/ra2/rules relative to test output directory.
			var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
			while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "mods", "ra2", "rules")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "Could not locate mods/ra2/rules directory");
			var rulesDir = Path.Combine(dir.FullName, "mods", "ra2", "rules");

			MiniYamlNode FindActor(string file, string actorName)
			{
				var nodes = MiniYaml.FromFile(Path.Combine(rulesDir, file));
				return nodes.FirstOrDefault(n => n.Key == actorName);
			}

			string GetTraitField(MiniYamlNode actor, string traitName, string fieldName)
			{
				var trait = actor.Value.Nodes.FirstOrDefault(n => n.Key == traitName);
				Assert.That(trait, Is.Not.Null, $"{actor.Key} missing {traitName}");
				var field = trait.Value.Nodes.FirstOrDefault(n => n.Key == fieldName);
				return field?.Value.Value;
			}

			var gacsph = FindActor("allied-structures.yaml", "gacsph");
			Assert.That(GetTraitField(gacsph, "ChronoshiftPower@chronoshift", "UseRa2DestinationRules"), Is.EqualTo("true"));
			Assert.That(GetTraitField(gacsph, "ChronoshiftPower@chronoshift", "KillCargo"), Is.EqualTo("False"));

			var vehicle = FindActor("defaults.yaml", "^Vehicle");
			Assert.That(GetTraitField(vehicle, "ChronoshiftableWithSpriteEffect", "Drowns"), Is.EqualTo("true"));

			var ship = FindActor("defaults.yaml", "^Ship");
			Assert.That(GetTraitField(ship, "ChronoshiftableWithSpriteEffect", "IsNaval"), Is.EqualTo("true"));

			var infantry = FindActor("defaults.yaml", "^Infantry");
			Assert.That(GetTraitField(infantry, "ChronoshiftableWithSpriteEffect", "ExplodeInstead"), Is.EqualTo("true"));

			var cleg = FindActor("allied-infantry.yaml", "cleg");
			Assert.That(GetTraitField(cleg, "ChronoshiftableWithSpriteEffect", "ExplodeInstead"), Is.EqualTo("false"));

			var ccomand = FindActor("allied-infantry.yaml", "ccomand");
			Assert.That(GetTraitField(ccomand, "ChronoshiftableWithSpriteEffect", "ExplodeInstead"), Is.EqualTo("false"));

			var ptroop = FindActor("allied-infantry.yaml", "ptroop");
			Assert.That(GetTraitField(ptroop, "ChronoshiftableWithSpriteEffect", "ExplodeInstead"), Is.EqualTo("true"));

			var civan = FindActor("soviet-infantry.yaml", "civan");
			Assert.That(GetTraitField(civan, "ChronoshiftableWithSpriteEffect", "ExplodeInstead"), Is.EqualTo("false"));

			var dlph = FindActor("allied-naval.yaml", "dlph");
			Assert.That(GetTraitField(dlph, "Chronoshiftable", "ExplodeInstead"), Is.EqualTo("true"));

			var sqd = FindActor("soviet-naval.yaml", "sqd");
			Assert.That(GetTraitField(sqd, "Chronoshiftable", "ExplodeInstead"), Is.EqualTo("true"));
		}

		[Test]
		public void BatchChronoshiftKillsAllTelefragVictimsBeforeMovingAnyArrivingUnit()
		{
			var fx = new ChronoshiftFixture(24);
			var chrono = fx.AddChronosphere(fx.OwnPlayer, new CPos(2, 2));

			var srcA = new CPos(5, 5);
			var srcB = new CPos(6, 5);
			var dstA = new CPos(14, 14);
			var dstB = new CPos(15, 14);

			var unitA = fx.AddMobileUnit("fv", fx.OwnPlayer, srcA, fx.TrackedLocomotor);
			var unitB = fx.AddMobileUnit("fv", fx.OwnPlayer, srcB, fx.TrackedLocomotor);
			var victimA = fx.AddMobileUnit("apoc", fx.EnemyPlayer, dstA, fx.TrackedLocomotor);
			var victimB = fx.AddMobileUnit("apoc", fx.EnemyPlayer, dstB, fx.TrackedLocomotor);

			var warping = new HashSet<Actor> { unitA, unitB };
			var claimed = new HashSet<CPos> { dstA, dstB };

			Teleport CreateTp(Actor u, CPos dst) => new(chrono, dst, null, false, false, null, false, false, default)
			{
				UseRa2DestinationRules = true,
				SourceCell = u.Location,
				WarpingOutActors = warping,
				ClaimedDestinations = claimed,
				IsNaval = false,
				Drowns = true
			};

			var tpA = CreateTp(unitA, dstA);
			var tpB = CreateTp(unitB, dstB);

			// First tick: both victims die BEFORE either arriving unit moves from source.
			Assert.That(tpA.Tick(unitA), Is.False);
			Assert.That(victimA.IsDead, Is.True);
			Assert.That(unitA.Location, Is.EqualTo(srcA), "Arriving unit must remain at SourceCell during Phase 1 telefrag");

			Assert.That(tpB.Tick(unitB), Is.False);
			Assert.That(victimB.IsDead, Is.True);
			Assert.That(unitB.Location, Is.EqualTo(srcB), "Second arriving unit must remain at SourceCell during Phase 1 telefrag");

			// Second tick: now both arriving units move to their destinations.
			Assert.That(tpA.Tick(unitA), Is.True);
			Assert.That(tpB.Tick(unitB), Is.True);
			Assert.That(unitA.IsDead, Is.False);
			Assert.That(unitB.IsDead, Is.False);
			Assert.That(unitA.Location, Is.EqualTo(dstA));
			Assert.That(unitB.Location, Is.EqualTo(dstB));
		}
	}
}
