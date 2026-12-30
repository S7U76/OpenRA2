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
using OpenRA.Effects;
using OpenRA.GameRules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Mods.RA2.Warheads;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class Ra2DeathDebrisTest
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

		sealed class StubPositionable : IPositionable
		{
			CPos location;
			WPos centerPosition;

			public StubPositionable(CPos location, WPos centerPosition)
			{
				this.location = location;
				this.centerPosition = centerPosition;
			}

			public CPos TopLeft => location;
			public WPos CenterPosition => centerPosition;
			public (CPos Cell, SubCell SubCell)[] OccupiedCells() => new[] { (location, SubCell.FullCell) };
			public bool IsLeavingCell(CPos cell, SubCell subCell = SubCell.Any) => false;
			public bool CanExistInCell(CPos cell) => true;
			public SubCell GetValidSubCell(SubCell preferred = SubCell.Any) => SubCell.FullCell;
			public SubCell GetAvailableSubCell(CPos cell, SubCell preferredSubCell = SubCell.Any, Actor ignoreActor = null, BlockedByActor check = BlockedByActor.All) => SubCell.FullCell;
			public bool CanEnterCell(CPos cell, Actor ignoreActor = null, BlockedByActor check = BlockedByActor.All) => true;
			public void SetPosition(Actor self, WPos pos) => centerPosition = pos;
			public void SetCenterPosition(Actor self, WPos pos) => centerPosition = pos;
			public void SetPosition(Actor self, CPos cell, SubCell subCell = SubCell.Any) => location = cell;
		}

		sealed class DebrisFixture
		{
			public readonly World World;
			public readonly Map Map;
			public readonly Ruleset Rules;
			public readonly ActorMap ActorMap;
			public readonly BuildingInfluence BuildingInfluence;
			public readonly Player Allies;
			public readonly Player Soviets;
			public readonly List<IEffect> Effects;

			readonly Dictionary<string, byte> terrainByName = new Dictionary<string, byte>();
			readonly CellLayer<short> cachedTerrain;
			readonly Dictionary<string, WeaponInfo> weapons = new Dictionary<string, WeaponInfo>();
			uint nextActorId = 1;

			public DebrisFixture(int seed = 12345, int size = 48)
			{
				var terrainNames = new[] { "Clear", "Water", "Bridge", "Road" };
				for (var i = 0; i < terrainNames.Length; i++)
					terrainByName[terrainNames[i]] = (byte)i;

				var terrainInfo = new StubTerrainInfo(terrainNames);
				Rules = (Ruleset)RuntimeHelpers.GetUninitializedObject(typeof(Ruleset));
				SetField(Rules, "TerrainInfo", terrainInfo);
				SetField(Rules, "Weapons", weapons);

				var grid = (MapGrid)RuntimeHelpers.GetUninitializedObject(typeof(MapGrid));
				SetField(grid, "Type", MapGridType.RectangularIsometric);
				SetField(grid, "MaximumTerrainHeight", (byte)8);
				SetField(grid, "MaximumTileSearchRange", 50);
				SetField(grid, "DefaultSubCell", (SubCell)2);
				var rampElemType = typeof(MapGrid).GetProperty("Ramps").PropertyType.GetElementType();
				var rampsArr = Array.CreateInstance(rampElemType, 21);
				for (var i = 0; i < rampsArr.Length; i++)
					rampsArr.SetValue(RuntimeHelpers.GetUninitializedObject(rampElemType), i);
				SetField(grid, "Ramps", rampsArr);

				Map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
				SetField(Map, "Grid", grid);
				SetField(Map, "Rules", Rules);
				SetField(Map, "<MapSize>k__BackingField", new int2(size, size));
				SetField(Map, "Bounds", new Rectangle(0, 0, size, size));
				SetField(Map, "projectionSafeBounds", Map.Bounds);
				SetField(Map, "<Height>k__BackingField", new CellLayer<byte>(MapGridType.RectangularIsometric, new Size(size, size)));
				SetField(Map, "<Ramp>k__BackingField", new CellLayer<byte>(MapGridType.RectangularIsometric, new Size(size, size)));
				SetField(Map, "<CustomTerrain>k__BackingField", new CellLayer<byte>(MapGridType.RectangularIsometric, new Size(size, size)));
				Map.CustomTerrain.Clear(terrainByName["Clear"]);
				cachedTerrain = new CellLayer<short>(MapGridType.RectangularIsometric, new Size(size, size));
				cachedTerrain.Clear(terrainByName["Clear"]);
				SetField(Map, "cachedTerrainIndexes", cachedTerrain);
				var cellProjection = new CellLayer<PPos[]>(MapGridType.RectangularIsometric, new Size(size, size));
				SetField(Map, "cellProjection", cellProjection);

				Effects = new List<IEffect>();
				World = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
				SetField(World, "Map", Map);
				SetField(World, "WorldTick", 0);
				SetField(World, "SharedRandom", new MersenneTwister(seed));
				SetField(World, "LocalRandom", new MersenneTwister(seed + 1));
				SetField(World, "actors", new Dictionary<uint, Actor>());
				SetField(World, "actorList", new List<Actor>());
				SetField(World, "effects", Effects);
				SetField(World, "unpartitionedEffects", new List<IEffect>());
				SetField(World, "syncedEffects", new List<ISync>());
				SetField(World, "frameEndActions", new Queue<Action<World>>());
				SetField(World, "Players", Array.Empty<Player>());
				SetField(World, "ActorAdded", (Action<Actor>)(_ => { }));
				SetField(World, "ActorRemoved", (Action<Actor>)(_ => { }));
				var traitDictField = typeof(World).GetField("TraitDict", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				traitDictField.SetValue(World, Activator.CreateInstance(traitDictField.FieldType, true));

				ActorMap = (ActorMap)RuntimeHelpers.GetUninitializedObject(typeof(ActorMap));
				SetField(ActorMap, "map", Map);
				SetField(ActorMap, "addActorPosition", new HashSet<Actor>());
				SetField(ActorMap, "removeActorPosition", new HashSet<Actor>());
				var influenceField = typeof(ActorMap).GetField("influence", BindingFlags.Instance | BindingFlags.NonPublic);
				var influenceArr = Array.CreateInstance(influenceField.FieldType.GetElementType(), 8);
				for (var i = 0; i < influenceArr.Length; i++)
					influenceArr.SetValue(Activator.CreateInstance(influenceField.FieldType.GetElementType(), Map), i);
				influenceField.SetValue(ActorMap, influenceArr);
				ActorMap.CustomMovementLayers = new ICustomMovementLayer[8];
				var cellTriggerField = typeof(ActorMap).GetField("cellTriggerInfluence", BindingFlags.Instance | BindingFlags.NonPublic);
				cellTriggerField.SetValue(ActorMap, Activator.CreateInstance(cellTriggerField.FieldType));
				SetField(World, "ActorMap", ActorMap);

				BuildingInfluence = new BuildingInfluence(World);
				var worldActor = CreateBareActor("world", null);
				SetField(World, "WorldActor", worldActor);
				worldActor.AddTrait(ActorMap);
				worldActor.AddTrait(BuildingInfluence);

				Allies = CreatePlayer("Allies");
				Soviets = CreatePlayer("Soviets");
				SetField(World, "Players", new[] { Allies, Soviets });
				World.SetWorldOwner(Allies);

				RegisterStockDebrisWeapons();
			}

			void RegisterStockDebrisWeapons()
			{
				var hePercentages = new[] { 100, 90, 90, 90, 25, 25, 40, 100, 100, 100, 100 };

				RegisterDebrisWeapon(
					"deathdebrisdbri-wm1",
					voxel: false,
					image: "dbri-wm1",
					maxXYVel: 20,
					zVelocity: new[] { 20, 34 },
					gravity: 1.4f,
					duration: 75,
					elasticity: 0,
					angularVelocity: new[] { 0, 0 },
					damage: 0,
					armorPercentages: null);

				RegisterDebrisWeapon(
					"deathdebrisdbris1sm",
					voxel: false,
					image: "dbris1sm",
					maxXYVel: 30,
					zVelocity: new[] { 20, 34 },
					gravity: 1.4f,
					duration: 75,
					elasticity: 0,
					angularVelocity: new[] { 0, 0 },
					damage: 10,
					armorPercentages: hePercentages);

				RegisterDebrisWeapon(
					"deathdebrisdbris1lg",
					voxel: false,
					image: "dbris1lg",
					maxXYVel: 25,
					zVelocity: new[] { 25, 44 },
					gravity: 1.4f,
					duration: 75,
					elasticity: 0,
					angularVelocity: new[] { 0, 0 },
					damage: 20,
					armorPercentages: hePercentages,
					expireSequence: "small_twlt");

				RegisterDebrisWeapon(
					"deathdebristire",
					voxel: true,
					image: "tire",
					maxXYVel: 10,
					zVelocity: new[] { 28, 32 },
					gravity: 1.4f,
					duration: 150,
					elasticity: 80,
					angularVelocity: new[] { 12, 24 },
					damage: 0,
					armorPercentages: null);
			}

			public WeaponInfo RegisterDebrisWeapon(
				string name,
				bool voxel,
				string image,
				int maxXYVel,
				int[] zVelocity,
				float gravity,
				int duration,
				int elasticity,
				int[] angularVelocity,
				int damage,
				int[] armorPercentages,
				string expireSequence = null)
			{
				var proj = new RA2DebrisInfo();
				SetField(proj, "Image", image);
				SetField(proj, "Voxel", voxel);
				SetField(proj, "MaxXYVel", maxXYVel);
				SetField(proj, "ZVelocity", zVelocity);
				SetField(proj, "Gravity", gravity);
				SetField(proj, "Duration", duration);
				SetField(proj, "Elasticity", elasticity);
				SetField(proj, "AngularVelocity", angularVelocity);
				SetField(proj, "ExpireSequence", expireSequence);

				var warheads = new List<IWarhead>();
				if (damage > 0)
				{
					var wh = new Ra2AreaDamageWarhead();
					SetField(wh, "Damage", damage);
					SetField(wh, "CellSpread", 0.5f);
					SetField(wh, "PercentAtMax", 0.5f);
					SetField(wh, "ArmorPercentages", armorPercentages ?? Array.Empty<int>());
					SetField(wh, "ValidTargets", new BitSet<TargetableType>("Ground", "Water", "Air"));
					warheads.Add(wh);
				}

				var weapon = (WeaponInfo)RuntimeHelpers.GetUninitializedObject(typeof(WeaponInfo));
				SetField(weapon, "Projectile", proj);
				SetField(weapon, "Warheads", warheads);
				proj.RulesetLoaded(Rules, weapon);
				weapons[name.ToLowerInvariant()] = weapon;
				return weapon;
			}

			public void SetTerrain(CPos cell, string terrainType)
			{
				var idx = terrainByName[terrainType];
				Map.CustomTerrain[cell] = idx;
				cachedTerrain[cell] = idx;
			}

			Player CreatePlayer(string name)
			{
				var p = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
				SetField(p, "InternalName", name);
				SetField(p, "World", World);
				SetField(p, "PlayerMask", new LongBitSet<PlayerBitMask>(name));
				SetField(p, "unlockRenderPlayer", Array.Empty<IUnlocksRenderPlayer>());
				var playerActor = CreateBareActor("player", p);
				SetField(p, "PlayerActor", playerActor);
				return p;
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
				SetField(actor, "<IsInWorld>k__BackingField", false);
				var csField = typeof(Actor).GetField("conditionStates", BindingFlags.Instance | BindingFlags.NonPublic);
				csField.SetValue(actor, Activator.CreateInstance(csField.FieldType));
				SetField(actor, "conditionTokens", new Dictionary<int, string>());
				var cache = new Dictionary<string, int>();
				SetField(actor, "conditionCache", cache);
				SetField(actor, "readOnlyConditionCache", cache);
				SetField(actor, "nextConditionToken", 1);
				SetField(actor, "created", true);
				var syncElemType = typeof(Actor).GetProperty("SyncHashes", BindingFlags.Instance | BindingFlags.NonPublic).PropertyType.GetElementType();
				SetField(actor, "SyncHashes", Array.CreateInstance(syncElemType, 0));
				return actor;
			}

			public Actor AddUnit(
				string name,
				Player owner,
				CPos cell,
				WVec? posOffset = null,
				string armorType = "heavy",
				int hp = 400,
				string[] debrisWeapons = null,
				int[] pieces = null,
				int[] maximums = null)
			{
				var actor = CreateBareActor(name, owner);
				var basePos = Map.CenterOfCell(cell) + (posOffset ?? WVec.Zero);
				var pos = new StubPositionable(cell, basePos);
				SetField(actor, "<OccupiesSpace>k__BackingField", pos);
				actor.AddTrait(pos);

				var armorInfo = new ArmorInfo();
				SetField(armorInfo, "Type", armorType);
				var armor = new Armor(armorInfo);
				actor.AddTrait(armor);

				var targetableInfo = new TargetableInfo();
				SetField(targetableInfo, "TargetTypes", new BitSet<TargetableType>("Ground"));
				var targetable = new Targetable(targetableInfo);
				actor.AddTrait(targetable);
				SetField(actor, "Targetables", new ITargetable[] { targetable });

				var healthInfo = new HealthInfo();
				SetField(healthInfo, "HP", hp);
				var infoTraits = (TypeDictionary)typeof(ActorInfo).GetField("traits", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(actor.Info);
				infoTraits.Add(healthInfo);
				infoTraits.Add(armorInfo);
				infoTraits.Add(targetableInfo);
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

				if (debrisWeapons != null)
				{
					var ddInfo = new RA2DeathDebrisInfo();
					SetField(ddInfo, "Weapons", debrisWeapons);
					SetField(ddInfo, "Pieces", pieces ?? new[] { 0, 2 });
					SetField(ddInfo, "Maximums", maximums ?? Array.Empty<int>());
					ddInfo.RulesetLoaded(Rules, actor.Info);
					var dd = new RA2DeathDebris(ddInfo);
					actor.AddTrait(dd);
					SetField(health, "notifyKilled", new INotifyKilled[] { dd });
				}

				World.Add(actor);
				if (cell.Layer == 0 || cell.Layer == CustomMovementLayerType.ElevatedBridge)
					ActorMap.AddInfluence(actor, pos);

				return actor;
			}

			public void FlushFrameEndTasks()
			{
				var queue = (Queue<Action<World>>)typeof(World).GetField("frameEndActions", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(World);
				while (queue.Count > 0)
					queue.Dequeue()(World);
			}

			public void StepEffects(int ticks = 1)
			{
				for (var t = 0; t < ticks; t++)
				{
					FlushFrameEndTasks();
					var snapshot = Effects.ToArray();
					foreach (var e in snapshot)
						e.Tick(World);
					FlushFrameEndTasks();
				}
			}
		}

		[Test]
		public void PieceCountUsesInclusiveMaxMinusOne()
		{
			var fixture = new DebrisFixture(seed: 42);
			var cell = new CPos(20, 14);

			// MaxDebris = 1 -> Random_Ranged(0, 0) -> always 0 pieces.
			var unitZero = fixture.AddUnit("test0", fixture.Allies, cell, debrisWeapons: new[] { "DeathDebrisDBRIS1LG" }, pieces: new[] { 0, 1 });
			for (var i = 0; i < 30; i++)
				Assert.That(unitZero.Trait<RA2DeathDebris>().SpawnDebris(unitZero), Is.EqualTo(0));

			// MaxDebris = 2 (standard tank) -> Random_Ranged(0, 1) -> strictly 0 or 1, never 2.
			var unitTank = fixture.AddUnit("mtnk", fixture.Allies, cell, debrisWeapons: new[] { "DeathDebrisDBRIS1LG", "DeathDebrisDBRIS1SM" }, pieces: new[] { 0, 2 });
			var countsTank = new HashSet<int>();
			for (var i = 0; i < 64; i++)
				countsTank.Add(unitTank.Trait<RA2DeathDebris>().SpawnDebris(unitTank));
			Assert.That(countsTank, Is.EquivalentTo(new[] { 0, 1 }));

			// Building 5..15 -> Random_Ranged(5, 14) -> all counts in [5, 14], never 15.
			var building = fixture.AddUnit("gapowr", fixture.Allies, cell, debrisWeapons: new[] { "DeathDebrisDBRIS1LG", "DeathDebrisDBRIS1SM" }, pieces: new[] { 5, 15 });
			var minSeen = int.MaxValue;
			var maxSeen = int.MinValue;
			for (var i = 0; i < 200; i++)
			{
				var c = building.Trait<RA2DeathDebris>().SpawnDebris(building);
				minSeen = Math.Min(minSeen, c);
				maxSeen = Math.Max(maxSeen, c);
			}

			Assert.That(minSeen, Is.EqualTo(5));
			Assert.That(maxSeen, Is.EqualTo(14));
		}

		[Test]
		public void VoxelDebrisCyclesMaximumsUntilRemainingSatisfied()
		{
			var fixture = new DebrisFixture(seed: 7);
			var cell = new CPos(20, 14);

			// HARV / CMIN: MinDebris=0, MaxDebris=6 -> 0..5 pieces, DebrisTypes=TIRE, DebrisMaximums=4.
			// Native while (remaining > 0) loop cycles DebrisTypes so rolling 5 still spawns all 5 tires.
			var harv = fixture.AddUnit("harv", fixture.Soviets, cell, debrisWeapons: new[] { "DeathDebrisTIRE" }, pieces: new[] { 0, 6 }, maximums: new[] { 4 });
			var maxSpawned = 0;
			for (var i = 0; i < 100; i++)
				maxSpawned = Math.Max(maxSpawned, harv.Trait<RA2DeathDebris>().SpawnDebris(harv));

			Assert.That(maxSpawned, Is.EqualTo(5));
		}

		[Test]
		public void WaterSuppressionAllowsBridgesAndAirborneUnits()
		{
			var fixture = new DebrisFixture(seed: 99);
			var waterCell = new CPos(20, 14);
			var landCell = new CPos(22, 14);
			fixture.SetTerrain(waterCell, "Water");
			fixture.SetTerrain(landCell, "Clear");

			// Naval / amphibious unit at water surface (height <= 10 leptons) -> suppressed (0 pieces).
			var ship = fixture.AddUnit("dest", fixture.Allies, waterCell, debrisWeapons: new[] { "DeathDebrisDBRIS1LG" }, pieces: new[] { 4, 6 });
			Assert.That(ship.Trait<RA2DeathDebris>().SpawnDebris(ship), Is.EqualTo(0));

			// Amphibious unit on land -> spawns debris.
			var lcrfOnLand = fixture.AddUnit("lcrf", fixture.Allies, landCell, debrisWeapons: new[] { "DeathDebrisDBRIS1LG" }, pieces: new[] { 4, 6 });
			Assert.That(lcrfOnLand.Trait<RA2DeathDebris>().SpawnDebris(lcrfOnLand), Is.GreaterThanOrEqualTo(4));

			// Unit on elevated bridge layer over water -> spawns debris.
			var bridgeCell = new CPos(waterCell.X, waterCell.Y, CustomMovementLayerType.ElevatedBridge);
			var tankOnBridge = fixture.AddUnit("mtnk", fixture.Allies, bridgeCell, posOffset: new WVec(0, 0, 208 * 724 / 104), debrisWeapons: new[] { "DeathDebrisDBRIS1LG" }, pieces: new[] { 4, 6 });
			Assert.That(tankOnBridge.Trait<RA2DeathDebris>().SpawnDebris(tankOnBridge), Is.GreaterThanOrEqualTo(4));

			// Airborne aircraft over water (height > 10 leptons) -> spawns debris in mid-air.
			var aircraftOverWater = fixture.AddUnit("orca", fixture.Allies, waterCell, posOffset: new WVec(0, 0, 250 * 724 / 104), debrisWeapons: new[] { "DeathDebrisDBRIS1LG" }, pieces: new[] { 4, 6 });
			Assert.That(aircraftOverWater.Trait<RA2DeathDebris>().SpawnDebris(aircraftOverWater), Is.GreaterThanOrEqualTo(4));
		}

		[Test]
		public void TireFliesOutBouncesAndStopsInsteadOfSpinningInPlace()
		{
			var fixture = new DebrisFixture(seed: 2026);
			var originCell = new CPos(24, 16);
			var originPos = fixture.Map.CenterOfCell(originCell);

			// Spawn 8 stock TIRE pieces and verify they fly out horizontally, arc upward, bounce, and terminate cleanly.
			var unit = fixture.AddUnit("fv", fixture.Allies, originCell, debrisWeapons: new[] { "DeathDebrisTIRE" }, pieces: new[] { 8, 9 }, maximums: new[] { 8 });
			var count = unit.Trait<RA2DeathDebris>().SpawnDebris(unit);
			Assert.That(count, Is.EqualTo(8));
			fixture.FlushFrameEndTasks();

			var tires = fixture.Effects.OfType<RA2Debris>().ToArray();
			Assert.That(tires.Length, Is.EqualTo(8));

			var maxHorizontalDist = 0;
			var maxHeight = 0;
			for (var tick = 0; tick < 160; tick++)
			{
				fixture.StepEffects(1);
				foreach (var t in tires)
				{
					if (!t.IsRemoved)
					{
						var delta = t.Position - originPos;
						maxHorizontalDist = Math.Max(maxHorizontalDist, delta.HorizontalLength);
						maxHeight = Math.Max(maxHeight, fixture.Map.DistanceAboveTerrain(t.Position).Length);
					}
				}
			}

			// Stock TIRE with Gravity=1.4, ZVelocity=28..32, MaxXYVel=10 travels > 2 cells (> 2048 WDist) and > 1500 WDist height.
			Assert.That(maxHorizontalDist, Is.GreaterThan(2048));
			Assert.That(maxHeight, Is.GreaterThan(1500));
			Assert.That(tires.All(t => t.IsRemoved), Is.True);

			// Regression test for spin-in-place bug: a zero-horizontal-velocity elastic tire must stop via Total_Speed < 2.5
			// well before Duration=150 instead of sitting on the ground spinning until tick 150.
			fixture.RegisterDebrisWeapon(
				"verticaltire",
				voxel: true,
				image: "tire",
				maxXYVel: 0,
				zVelocity: new[] { 10, 10 },
				gravity: 1.4f,
				duration: 150,
				elasticity: 50,
				angularVelocity: new[] { 12, 24 },
				damage: 0,
				armorPercentages: null);

			var dropUnit = fixture.AddUnit("drop", fixture.Allies, originCell, debrisWeapons: new[] { "verticaltire" }, pieces: new[] { 1, 2 }, maximums: new[] { 1 });
			dropUnit.Trait<RA2DeathDebris>().SpawnDebris(dropUnit);
			fixture.FlushFrameEndTasks();
			var verticalTire = fixture.Effects.OfType<RA2Debris>().Single();

			fixture.StepEffects(60);
			Assert.That(verticalTire.IsRemoved, Is.True);
			Assert.That(verticalTire.Age, Is.LessThan(60));
		}

		[Test]
		public void ImpactWarheadDamagesOnLandZeroOnWaterAndWoodVisualOnly()
		{
			var cell = new CPos(22, 16);

			// 1. DBRIS1LG (Damage=20, HE) landing vertically on land deals area damage.
			var landLg = new DebrisFixture(seed: 11);
			landLg.RegisterDebrisWeapon("testlg", false, "dbris1lg", 0, new[] { 20, 20 }, 1.4f, 75, 0, new[] { 0, 0 }, 20, new[] { 100, 100, 100, 100, 100 });
			var victimLg = landLg.AddUnit("victim", landLg.Soviets, cell, armorType: "none", hp: 200);
			var spawnerLg = landLg.AddUnit("src", landLg.Allies, cell, debrisWeapons: new[] { "testlg" }, pieces: new[] { 1, 2 });
			spawnerLg.Trait<RA2DeathDebris>().SpawnDebris(spawnerLg);
			landLg.StepEffects(60);
			Assert.That(victimLg.Trait<IHealth>().HP, Is.EqualTo(180));

			// 2. DBRIS1SM (Damage=10, HE) landing vertically on land deals 10 damage (even though TWLT024 visual is absent).
			var landSm = new DebrisFixture(seed: 11);
			landSm.RegisterDebrisWeapon("testsm", false, "dbris1sm", 0, new[] { 20, 20 }, 1.4f, 75, 0, new[] { 0, 0 }, 10, new[] { 100, 100, 100, 100, 100 });
			var victimSm = landSm.AddUnit("victim", landSm.Soviets, cell, armorType: "none", hp: 200);
			var spawnerSm = landSm.AddUnit("src", landSm.Allies, cell, debrisWeapons: new[] { "testsm" }, pieces: new[] { 1, 2 });
			spawnerSm.Trait<RA2DeathDebris>().SpawnDebris(spawnerSm);
			landSm.StepEffects(60);
			Assert.That(victimSm.Trait<IHealth>().HP, Is.EqualTo(190));

			// 3. DBRI-WM1 (wood/brick debris, ExpireAnim == null) deals 0 damage on land impact.
			var landWood = new DebrisFixture(seed: 11);
			landWood.RegisterDebrisWeapon("testwm", false, "dbri-wm1", 0, new[] { 20, 20 }, 1.4f, 75, 0, new[] { 0, 0 }, 0, null);
			var victimWood = landWood.AddUnit("victim", landWood.Soviets, cell, armorType: "none", hp: 200);
			var spawnerWood = landWood.AddUnit("src", landWood.Allies, cell, debrisWeapons: new[] { "testwm" }, pieces: new[] { 1, 2 });
			spawnerWood.Trait<RA2DeathDebris>().SpawnDebris(spawnerWood);
			landWood.StepEffects(60);
			Assert.That(victimWood.Trait<IHealth>().HP, Is.EqualTo(200));

			// 4. DBRIS1LG launched from land onto a Water cell deals 0 damage on water impact.
			var waterHit = new DebrisFixture(seed: 11);
			waterHit.SetTerrain(cell, "Water");
			waterHit.RegisterDebrisWeapon("testwaterlg", false, "dbris1lg", 0, new[] { 20, 20 }, 1.4f, 75, 0, new[] { 0, 0 }, 20, new[] { 100, 100, 100, 100, 100 });
			var victimWater = waterHit.AddUnit("ship", waterHit.Soviets, cell, armorType: "none", hp: 200);
			var airSrc = waterHit.AddUnit("orca", waterHit.Allies, cell, posOffset: new WVec(0, 0, 200 * 724 / 104), debrisWeapons: new[] { "testwaterlg" }, pieces: new[] { 1, 2 });
			airSrc.Trait<RA2DeathDebris>().SpawnDebris(airSrc);
			waterHit.StepEffects(80);
			Assert.That(victimWater.Trait<IHealth>().HP, Is.EqualTo(200));
		}

		[Test]
		public void MultiplayerSyncHashMatchesAcrossWorlds()
		{
			var worldA = new DebrisFixture(seed: 77777);
			var worldB = new DebrisFixture(seed: 77777);
			var center = new CPos(24, 16);

			var victimA = worldA.AddUnit("victim", worldA.Soviets, center + new CVec(1, 0), armorType: "light", hp: 500);
			var victimB = worldB.AddUnit("victim", worldB.Soviets, center + new CVec(1, 0), armorType: "light", hp: 500);

			var bldgA = worldA.AddUnit("gaweap", worldA.Allies, center, debrisWeapons: new[] { "DeathDebrisDBRIS1LG", "DeathDebrisDBRIS1SM" }, pieces: new[] { 8, 15 });
			var bldgB = worldB.AddUnit("gaweap", worldB.Allies, center, debrisWeapons: new[] { "DeathDebrisDBRIS1LG", "DeathDebrisDBRIS1SM" }, pieces: new[] { 8, 15 });

			var tiresA = worldA.AddUnit("harv", worldA.Allies, center, debrisWeapons: new[] { "DeathDebrisTIRE" }, pieces: new[] { 4, 6 }, maximums: new[] { 4 });
			var tiresB = worldB.AddUnit("harv", worldB.Allies, center, debrisWeapons: new[] { "DeathDebrisTIRE" }, pieces: new[] { 4, 6 }, maximums: new[] { 4 });

			Assert.That(bldgA.Trait<RA2DeathDebris>().SpawnDebris(bldgA), Is.EqualTo(bldgB.Trait<RA2DeathDebris>().SpawnDebris(bldgB)));
			Assert.That(tiresA.Trait<RA2DeathDebris>().SpawnDebris(tiresA), Is.EqualTo(tiresB.Trait<RA2DeathDebris>().SpawnDebris(tiresB)));

			for (var tick = 0; tick < 160; tick++)
			{
				worldA.StepEffects(1);
				worldB.StepEffects(1);
				Assert.That(worldA.World.SyncHash(), Is.EqualTo(worldB.World.SyncHash()), $"SyncHash diverged at tick {tick}");
			}

			Assert.That(victimA.Trait<IHealth>().HP, Is.EqualTo(victimB.Trait<IHealth>().HP));
			Assert.That(worldA.Effects.Count, Is.EqualTo(0));
			Assert.That(worldB.Effects.Count, Is.EqualTo(0));
		}

		[Test]
		public void StandaloneVoxelDebrisStaysCenteredWithoutOffCenterHvaOrbit()
		{
			// Build a minimal centered 6x2x6 voxel limb matching tire.vxl bounds (-2.9..+2.9).
			var spanStarts = new int[6 * 2];
			Array.Fill(spanStarts, -1);
			spanStarts[0] = 0;
			var spanData = new byte[] { 2, 2, 16, 0, 16, 0, 2 }; // skip=2, count=2 voxels (color=16, norm=0), trailing count=2
			var limb = new Ra2VxlLimb(
				"TIRE01",
				6, 2, 6, 4,
				1f / 12f,
				new float3(-2.9f, -0.76f, -2.9f),
				new float3(2.9f, 0.76f, 2.9f),
				spanStarts,
				spanData);

			var vxl = (Ra2VxlFile)RuntimeHelpers.GetUninitializedObject(typeof(Ra2VxlFile));
			SetField(vxl, "Limbs", new[] { limb });

			// Synthetic VPL identity shade table (32 * 256 bytes after 16 + 768 byte header).
			var vplBytes = new byte[16 + 768 + 32 * 256];
			for (var shade = 0; shade < 32; shade++)
				for (var col = 0; col < 256; col++)
					vplBytes[16 + 768 + shade * 256 + col] = (byte)col;
			var vpl = new Ra2VplFile(new MemoryStream(vplBytes));

			// Off-center HVA translation matching tire.hva (-13.93, -5.37, +5.00 scaled).
			var offCenterHva = (Ra2HvaFile)RuntimeHelpers.GetUninitializedObject(typeof(Ra2HvaFile));
			SetField(offCenterHva, "FrameCount", 1);
			SetField(offCenterHva, "LimbCount", 1);
			SetField(offCenterHva, "transforms", new[] { Ra2Matrix3D.CreateTranslation(-13.93f, -5.37f, 5.00f) });

			var rasterizer = new Ra2VoxelRasterizer();
			var maxWithoutHva = 0f;
			var maxWithHva = 0f;

			for (var f = 0; f < 16; f++)
			{
				var yaw = Ra2VoxelMath.FacingIndexToRa2YawRadians(f, 16);
				var rot = Ra2Matrix3D.Multiply(
					Ra2Matrix3D.CreateRotationZ(yaw),
					Ra2Matrix3D.Multiply(Ra2Matrix3D.CreateRotationY(0.5f), Ra2Matrix3D.CreateRotationX(0.4f)));
				var worldMat = Ra2Matrix3D.Multiply(Ra2VoxelMath.IsoView, rot);

				var centered = rasterizer.RasterizeBody(vxl, null, 0, worldMat, vpl);
				var orbiting = rasterizer.RasterizeBody(vxl, offCenterHva, 0, worldMat, vpl);

				maxWithoutHva = MathF.Max(maxWithoutHva, MathF.Max(MathF.Abs(centered.SpriteOffset.X), MathF.Abs(centered.SpriteOffset.Y)));
				maxWithHva = MathF.Max(maxWithHva, MathF.Max(MathF.Abs(orbiting.SpriteOffset.X), MathF.Abs(orbiting.SpriteOffset.Y)));
			}

			Assert.That(maxWithoutHva, Is.LessThanOrEqualTo(3.5f), "Centered voxel debris without HVA should spin in place.");
			Assert.That(maxWithHva, Is.GreaterThan(10f), "Off-center HVA translation causes wide orbital swing when applied.");
		}
	}
}
