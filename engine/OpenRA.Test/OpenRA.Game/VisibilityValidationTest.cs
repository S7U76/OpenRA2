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
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Network;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class VisibilityValidationTest
	{
		[OneTimeSetUp]
		public void SetUp()
		{
			Log.AddChannel("debug", null);
		}

		sealed class MockVisibilityModifier : IVisibilityModifier
		{
			readonly bool isVisible;
			public MockVisibilityModifier(bool isVisible) => this.isVisible = isVisible;
			public bool IsVisible(Actor self, Player byPlayer) => isVisible;
		}

		sealed class MockDefaultVisibility : IDefaultVisibility
		{
			readonly bool isVisible;
			public MockDefaultVisibility(bool isVisible) => this.isVisible = isVisible;
			public bool IsVisible(Actor self, Player byPlayer) => isVisible;
		}

		sealed class MockOccupiesSpace : IOccupySpace
		{
			readonly CPos location;
			public MockOccupiesSpace(CPos location) => this.location = location;
			public CPos TopLeft => location;
			public WPos CenterPosition => new WPos(location.X * 1024, location.Y * 1024, 0);
			public (CPos Cell, SubCell SubCell)[] OccupiedCells() => new[] { (location, SubCell.FullCell) };
		}

		sealed class MockAttackBaseInfo : AttackBaseInfo
		{
			public override object Create(ActorInitializer init) => null;
		}

		sealed class MockShroud : Shroud
		{
			Func<CPos, bool> isExploredFunc;
			Func<CPos, bool> isVisibleFunc;

			public static MockShroud Create(Func<CPos, bool> isExplored, Func<CPos, bool> isVisible = null)
			{
				var mock = (MockShroud)RuntimeHelpers.GetUninitializedObject(typeof(MockShroud));
				mock.isExploredFunc = isExplored;
				mock.isVisibleFunc = isVisible ?? (_ => false);
				return mock;
			}

			public override bool IsExplored(CPos cell) => isExploredFunc != null && isExploredFunc(cell);
			public override bool IsVisible(CPos cell) => isVisibleFunc != null && isVisibleFunc(cell);
			public override bool IsExplored(WPos pos) => isExploredFunc != null && isExploredFunc(new CPos(pos.X / 1024, pos.Y / 1024));
			public override bool IsVisible(WPos pos) => isVisibleFunc != null && isVisibleFunc(new CPos(pos.X / 1024, pos.Y / 1024));
		}

		static void SetField(object obj, string fieldName, object value)
		{
			var type = obj.GetType();
			while (type != null)
			{
				var field = type.GetField(fieldName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
					?? type.GetField($"<{fieldName}>k__BackingField", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
				if (field != null)
				{
					field.SetValue(obj, value);
					return;
				}

				type = type.BaseType;
			}
		}

		static Player CreateTestPlayer(string name, int clientIndex, bool isBot = false, Shroud shroud = null)
		{
			var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
			SetField(player, "PlayerName", name);
			SetField(player, "ClientIndex", clientIndex);
			SetField(player, "IsBot", isBot);
			var mask = new LongBitSet<PlayerBitMask>($"Player_{clientIndex}");
			SetField(player, "PlayerMask", mask);
			if (shroud != null)
				SetField(player, "Shroud", shroud);
			return player;
		}

		static void SetEnemies(Player p1, Player p2)
		{
			p1.EnemyPlayersMask = p1.EnemyPlayersMask.Union(p2.PlayerMask);
			p2.EnemyPlayersMask = p2.EnemyPlayersMask.Union(p1.PlayerMask);
		}

		static void SetAllies(Player p1, Player p2)
		{
			p1.AlliedPlayersMask = p1.AlliedPlayersMask.Union(p2.PlayerMask);
			p2.AlliedPlayersMask = p2.AlliedPlayersMask.Union(p1.PlayerMask);
		}

		static Actor CreateTestActor(Player owner, CPos location, bool isBuilding = false, bool isCombatUnit = true, bool isStealthed = false, bool isVisible = true)
		{
			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			SetField(actor, "Owner", owner);
			SetField(actor, "IsInWorld", true);
			SetField(actor, "OccupiesSpace", new MockOccupiesSpace(location));

			var traits = new List<TraitInfo>();
			if (isBuilding)
				traits.Add(new FrozenUnderFogInfo());
			if (isCombatUnit)
				traits.Add(new MockAttackBaseInfo());

			var actorInfo = new ActorInfo(isBuilding ? "building" : "tank", traits.ToArray());
			SetField(actor, "Info", actorInfo);

			var visibilityModifiers = isStealthed
				? new IVisibilityModifier[] { new MockVisibilityModifier(false) }
				: Array.Empty<IVisibilityModifier>();
			SetField(actor, "visibilityModifiers", visibilityModifiers);
			SetField(actor, "defaultVisibility", new MockDefaultVisibility(isVisible));

			return actor;
		}

		static FrozenActor CreateTestFrozenActor(Player viewer, Player owner, bool visible = true, bool hidden = false)
		{
			var frozen = (FrozenActor)RuntimeHelpers.GetUninitializedObject(typeof(FrozenActor));
			SetField(frozen, "Viewer", viewer);
			SetField(frozen, "Owner", owner);
			SetField(frozen, "Visible", visible);
			SetField(frozen, "Hidden", hidden);
			return frozen;
		}

		[TestCase(TestName = "A tank approaching an enemy within 2 cells is permitted for natural close combat")]
		public void TestTankApproachingEnemyWithin2CellsAllowed()
		{
			var player1 = CreateTestPlayer("Player1", 1);
			var player2 = CreateTestPlayer("Player2", 2);
			SetEnemies(player1, player2);

			var tank = CreateTestActor(player1, new CPos(10, 10), isCombatUnit: true);
			// Enemy tank at (12, 10) is within 2 cells, but currently obscured/in fog
			var enemy = CreateTestActor(player2, new CPos(12, 10), isCombatUnit: true, isVisible: false);

			var order = new Order("Attack", tank, Target.FromActor(enemy), false);
			var isValid = ValidateOrder.ValidateTargetVisibility(null, tank, order.Target, order.OrderString);
			Assert.That(isValid, Is.True, "Tank approaching an enemy within 2 cells must be permitted for natural close-range combat.");
		}

		[TestCase(TestName = "A tank approaching an enemy within 3 cells is permitted for natural close combat")]
		public void TestTankApproachingEnemyWithin3CellsAllowed()
		{
			var player1 = CreateTestPlayer("Player1", 1);
			var player2 = CreateTestPlayer("Player2", 2);
			SetEnemies(player1, player2);

			var tank = CreateTestActor(player1, new CPos(10, 10), isCombatUnit: true);
			// Enemy tank at (13, 10) is within 3 cells, but currently obscured/in fog
			var enemy = CreateTestActor(player2, new CPos(13, 10), isCombatUnit: true, isVisible: false);

			var order = new Order("Attack", tank, Target.FromActor(enemy), false);
			var isValid = ValidateOrder.ValidateTargetVisibility(null, tank, order.Target, order.OrderString);
			Assert.That(isValid, Is.True, "Tank approaching an enemy within 3 cells must be permitted for natural close-range combat.");
		}

		[TestCase(TestName = "An enemy far away under unexplored shroud is rejected as a map-hack exploit")]
		public void TestEnemyFarAwayUnderUnexploredShroudRejected()
		{
			var player1 = CreateTestPlayer("Player1", 1);
			var player2 = CreateTestPlayer("Player2", 2);
			SetEnemies(player1, player2);

			var tank = CreateTestActor(player1, new CPos(10, 10), isCombatUnit: true);
			// Enemy is 50 cells away in unexplored territory
			var enemy = CreateTestActor(player2, new CPos(60, 60), isCombatUnit: true, isVisible: false);

			var order = new Order("Attack", tank, Target.FromActor(enemy), false);
			var isValid = ValidateOrder.ValidateTargetVisibility(null, tank, order.Target, order.OrderString);
			Assert.That(isValid, Is.False, "Direct targeting of an enemy far away under unexplored shroud must be rejected as an exploit.");
		}

		[TestCase(TestName = "A genuinely cloaked or undetectable enemy is rejected even at close range")]
		public void TestGenuinelyCloakedEnemyRejectedAtCloseRange()
		{
			var player1 = CreateTestPlayer("Player1", 1);
			var player2 = CreateTestPlayer("Player2", 2);
			SetEnemies(player1, player2);

			var tank = CreateTestActor(player1, new CPos(10, 10), isCombatUnit: true);
			// Cloaked/submerged enemy within 1 cell at (11, 10), but stealth modifier conceals it
			var cloakedEnemy = CreateTestActor(player2, new CPos(11, 10), isCombatUnit: true, isStealthed: true, isVisible: false);

			var order = new Order("Attack", tank, Target.FromActor(cloakedEnemy), false);
			var isValid = ValidateOrder.ValidateTargetVisibility(null, tank, order.Target, order.OrderString);
			Assert.That(isValid, Is.False, "Targeting a genuinely cloaked enemy without detection must be rejected even at close range.");
		}

		[TestCase(TestName = "Automatic weapon targeting functions independently from player order validation")]
		public void TestAutoTargetVsExplicitOrderSeparation()
		{
			var player1 = CreateTestPlayer("Player1", 1);
			var player2 = CreateTestPlayer("Player2", 2);
			SetEnemies(player1, player2);

			var tank = CreateTestActor(player1, new CPos(10, 10), isCombatUnit: true);
			var visibleEnemy = CreateTestActor(player2, new CPos(12, 10), isCombatUnit: true, isVisible: true);
			var hiddenRemoteEnemy = CreateTestActor(player2, new CPos(50, 50), isCombatUnit: true, isVisible: false);

			// 1. Explicit player network order against visible enemy -> Allowed
			var validOrder = new Order("Attack", tank, Target.FromActor(visibleEnemy), false);
			Assert.That(ValidateOrder.ValidateTargetVisibility(null, tank, validOrder.Target, validOrder.OrderString), Is.True);

			// 2. Explicit player network order injected against remote hidden enemy -> Rejected
			var cheatOrder = new Order("Attack", tank, Target.FromActor(hiddenRemoteEnemy), false);
			Assert.That(ValidateOrder.ValidateTargetVisibility(null, tank, cheatOrder.Target, cheatOrder.OrderString), Is.False);

			// 3. Automatic targeting (AutoTarget) is a local simulation trait that scans without generating network orders.
			// It queries CanBeViewedByPlayer and directly commands AttackTarget without passing through network OrderValidation.
			Assert.That(visibleEnemy.CanBeViewedByPlayer(player1), Is.True, "Visible enemy can be auto-targeted by local weapon systems.");
			Assert.That(hiddenRemoteEnemy.CanBeViewedByPlayer(player1), Is.False, "Remote hidden enemy cannot be auto-targeted by local weapon systems.");
		}

		[TestCase(TestName = "Normal attack-move and terrain combat targeting is preserved")]
		public void TestAttackMoveAndCombatBehaviorPreserved()
		{
			var player1 = CreateTestPlayer("Player1", 1);
			var tank = CreateTestActor(player1, new CPos(10, 10), isCombatUnit: true);

			// Attack-move to a distant terrain cell under fog/shroud
			var attackMoveTarget = Target.FromPos(new WPos(50000, 50000, 0));
			var attackMoveOrder = new Order("AttackMove", tank, attackMoveTarget, false);
			Assert.That(ValidateOrder.ValidateTargetVisibility(null, tank, attackMoveOrder.Target, attackMoveOrder.OrderString), Is.True,
				"Attack-move towards destination cells under fog or shroud must always be permitted.");

			// Force-fire on ground
			var forceFireOrder = new Order("ForceAttack", tank, attackMoveTarget, false);
			Assert.That(ValidateOrder.ValidateTargetVisibility(null, tank, forceFireOrder.Target, forceFireOrder.OrderString), Is.True,
				"Force-fire on ground terrain must always be permitted.");
		}

		[TestCase(TestName = "Direct targeting of visible enemy actor is permitted")]
		public void TestDirectTargetingOfVisibleEnemyActorAllowed()
		{
			var player1 = CreateTestPlayer("Player1", 1);
			var player2 = CreateTestPlayer("Player2", 2);
			SetEnemies(player1, player2);

			var attacker = CreateTestActor(player1, new CPos(10, 10));
			var visibleEnemy = CreateTestActor(player2, new CPos(12, 12), isVisible: true);

			var order = new Order("Attack", attacker, Target.FromActor(visibleEnemy), false);
			var isValid = ValidateOrder.ValidateTargetVisibility(null, attacker, order.Target, order.OrderString);
			Assert.That(isValid, Is.True, "Visible enemy actor must be valid target.");
		}

		[TestCase(TestName = "Direct targeting of enemy building under fog is rejected (must use FrozenActor)")]
		public void TestDirectTargetingOfHiddenEnemyBuildingUnderFogRejected()
		{
			var player1 = CreateTestPlayer("Player1", 1);
			var player2 = CreateTestPlayer("Player2", 2);
			SetEnemies(player1, player2);

			var attacker = CreateTestActor(player1, new CPos(10, 10));
			// Building has FrozenUnderFogInfo but is currently not visible in fog
			var enemyBuilding = CreateTestActor(player2, new CPos(20, 20), isBuilding: true, isVisible: false);

			var order = new Order("Attack", attacker, Target.FromActor(enemyBuilding), false);
			var isValid = ValidateOrder.ValidateTargetVisibility(null, attacker, order.Target, order.OrderString);
			Assert.That(isValid, Is.False, "Direct TargetType.Actor targeting of building under fog must be rejected.");
		}

		[TestCase(TestName = "Friendly and allied unit targeting under fog is permitted")]
		public void TestFriendlyUnitTargetingUnderFogAllowed()
		{
			var player1 = CreateTestPlayer("Player1", 1);
			var ally = CreateTestPlayer("Ally", 2);
			SetAllies(player1, ally);

			var medic = CreateTestActor(player1, new CPos(10, 10));
			// Own damaged unit in fog
			var friendlyUnit = CreateTestActor(player1, new CPos(40, 40), isVisible: false);
			// Allied unit in fog
			var alliedUnit = CreateTestActor(ally, new CPos(45, 45), isVisible: false);

			var healOwnOrder = new Order("Heal", medic, Target.FromActor(friendlyUnit), false);
			Assert.That(ValidateOrder.ValidateTargetVisibility(null, medic, healOwnOrder.Target, healOwnOrder.OrderString), Is.True,
				"Targeting own friendly unit under fog must be permitted.");

			var healAllyOrder = new Order("Heal", medic, Target.FromActor(alliedUnit), false);
			Assert.That(ValidateOrder.ValidateTargetVisibility(null, medic, healAllyOrder.Target, healAllyOrder.OrderString), Is.True,
				"Targeting allied unit under fog must be permitted.");
		}

		[TestCase(TestName = "Legitimate FrozenActor targeting of scouted building under fog is permitted")]
		public void TestLegitimateFrozenActorTargetingAllowed()
		{
			var player1 = CreateTestPlayer("Player1", 1);
			var enemy = CreateTestPlayer("Enemy", 2);
			SetEnemies(player1, enemy);

			var attacker = CreateTestActor(player1, new CPos(10, 10));
			// FrozenActor belonging to player1's vision layer
			var legitimateFrozen = CreateTestFrozenActor(viewer: player1, owner: enemy, visible: true, hidden: false);

			var order = new Order("Attack", attacker, Target.FromFrozenActor(legitimateFrozen), false);
			var isValid = ValidateOrder.ValidateTargetVisibility(null, attacker, order.Target, order.OrderString);
			Assert.That(isValid, Is.True, "Legitimate FrozenActor belonging to player must be permitted.");
		}

		[TestCase(TestName = "Foreign or spoofed FrozenActor belonging to another player is rejected")]
		public void TestForeignOrSpoofedFrozenActorRejected()
		{
			var player1 = CreateTestPlayer("Player1", 1);
			var player2 = CreateTestPlayer("Player2", 2);
			var enemy = CreateTestPlayer("Enemy", 3);
			SetEnemies(player1, enemy);
			SetEnemies(player2, enemy);

			var attacker = CreateTestActor(player1, new CPos(10, 10));
			// Spoofed FrozenActor that belongs to player2's vision, injected into player1's order
			var spoofedFrozen = CreateTestFrozenActor(viewer: player2, owner: enemy, visible: true, hidden: false);

			var order = new Order("Attack", attacker, Target.FromFrozenActor(spoofedFrozen), false);
			var isValid = ValidateOrder.ValidateTargetVisibility(null, attacker, order.Target, order.OrderString);
			Assert.That(isValid, Is.False, "Foreign FrozenActor belonging to a different player must be rejected.");
		}

		[TestCase(TestName = "Undiscovered or hidden FrozenActor targeting is rejected")]
		public void TestHiddenOrInvalidFrozenActorRejected()
		{
			var player1 = CreateTestPlayer("Player1", 1);
			var enemy = CreateTestPlayer("Enemy", 2);
			SetEnemies(player1, enemy);

			var attacker = CreateTestActor(player1, new CPos(10, 10));

			// Hidden (never discovered) FrozenActor
			var hiddenFrozen = CreateTestFrozenActor(viewer: player1, owner: enemy, visible: true, hidden: true);
			var orderHidden = new Order("Attack", attacker, Target.FromFrozenActor(hiddenFrozen), false);
			Assert.That(ValidateOrder.ValidateTargetVisibility(null, attacker, orderHidden.Target, orderHidden.OrderString), Is.False,
				"Hidden (undiscovered) FrozenActor must be rejected.");

			// Invisible FrozenActor
			var invisibleFrozen = CreateTestFrozenActor(viewer: player1, owner: enemy, visible: false, hidden: false);
			var orderInvisible = new Order("Attack", attacker, Target.FromFrozenActor(invisibleFrozen), false);
			Assert.That(ValidateOrder.ValidateTargetVisibility(null, attacker, orderInvisible.Target, orderInvisible.OrderString), Is.False,
				"Invisible FrozenActor must be rejected.");

			// Invalid (disposed) FrozenActor with null Owner
			var disposedFrozen = CreateTestFrozenActor(viewer: player1, owner: null, visible: true, hidden: false);
			var orderDisposed = new Order("Attack", attacker, Target.FromFrozenActor(disposedFrozen), false);
			Assert.That(ValidateOrder.ValidateTargetVisibility(null, attacker, orderDisposed.Target, orderDisposed.OrderString), Is.False,
				"Invalid/disposed FrozenActor must be rejected.");
		}

		[TestCase(TestName = "Bot orders bypass visibility checks")]
		public void TestBotOrderBypassesVisibilityChecks()
		{
			var botPlayer = CreateTestPlayer("BotPlayer", 1, isBot: true);
			var enemy = CreateTestPlayer("Enemy", 2);
			SetEnemies(botPlayer, enemy);

			var botUnit = CreateTestActor(botPlayer, new CPos(10, 10));
			// Hidden enemy in fog
			var hiddenEnemy = CreateTestActor(enemy, new CPos(50, 50), isVisible: false);

			var order = new Order("Attack", botUnit, Target.FromActor(hiddenEnemy), false);

			var orderManager = new OrderManager(new EchoConnection());
			orderManager.LobbyInfo.Clients = new List<Session.Client>
			{
				new() { Index = 1, Name = "BotPlayer", Bot = "HackyAI", BotControllerClientIndex = 0 }
			};

			var validator = new ValidateOrder();
			// Bot order executed by client 0 (controller)
			var result = validator.OrderValidation(orderManager, null, 0, order);
			Assert.That(result, Is.True, "Bot orders must bypass human visibility validation.");
		}

		[TestCase(TestName = "Replay playback bypasses visibility checks")]
		public void TestReplayBypassesVisibilityChecks()
		{
			var humanPlayer = CreateTestPlayer("Human", 1, isBot: false);
			var enemy = CreateTestPlayer("Enemy", 2);
			SetEnemies(humanPlayer, enemy);

			var unit = CreateTestActor(humanPlayer, new CPos(10, 10));
			var hiddenEnemy = CreateTestActor(enemy, new CPos(50, 50), isVisible: false);

			var order = new Order("Attack", unit, Target.FromActor(hiddenEnemy), false);

			var replayConn = (ReplayConnection)RuntimeHelpers.GetUninitializedObject(typeof(ReplayConnection));
			var orderManager = new OrderManager(replayConn);
			orderManager.LobbyInfo.Clients = new List<Session.Client>
			{
				new() { Index = 1, Name = "Human", Bot = null }
			};

			// Replay world mock with ReplayConnection
			var replayWorld = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			SetField(replayWorld, "OrderManager", orderManager);

			var validator = new ValidateOrder();
			var result = validator.OrderValidation(orderManager, replayWorld, 1, order);
			Assert.That(result, Is.True, "Replay execution must bypass visibility validation to preserve determinism.");
		}

		[TestCase(TestName = "An enemy within 2 cells under unexplored shroud is rejected (cannot exploit proximity exception)")]
		public void TestTankCannotTargetEnemyWithin2CellsUnderUnexploredShroud()
		{
			// Target cell is under unexplored pitch-black shroud (isExplored = false)
			var shroud = MockShroud.Create(isExplored: _ => false, isVisible: _ => false);
			var player1 = CreateTestPlayer("Player1", 1, shroud: shroud);
			var player2 = CreateTestPlayer("Player2", 2);
			SetEnemies(player1, player2);

			var tank = CreateTestActor(player1, new CPos(10, 10), isCombatUnit: true);
			// Enemy tank at (12, 10) is within 2 cells, but under pitch-black unexplored shroud
			var enemy = CreateTestActor(player2, new CPos(12, 10), isCombatUnit: true, isVisible: false);

			var order = new Order("Attack", tank, Target.FromActor(enemy), false);
			var isValid = ValidateOrder.ValidateTargetVisibility(null, tank, order.Target, order.OrderString);
			Assert.That(isValid, Is.False, "Enemy under pitch-black unexplored shroud must be rejected even if within 2 cells.");
		}

		[TestCase(TestName = "An enemy within 2 cells in explored fog is allowed for close-range combat")]
		public void TestTankCanTargetEnemyWithin2CellsInExploredFog()
		{
			// Target cell has been explored (isExplored = true) but is currently under fog (isVisible = false)
			var shroud = MockShroud.Create(isExplored: _ => true, isVisible: _ => false);
			var player1 = CreateTestPlayer("Player1", 1, shroud: shroud);
			var player2 = CreateTestPlayer("Player2", 2);
			SetEnemies(player1, player2);

			var tank = CreateTestActor(player1, new CPos(10, 10), isCombatUnit: true);
			var enemy = CreateTestActor(player2, new CPos(12, 10), isCombatUnit: true, isVisible: false);

			var order = new Order("Attack", tank, Target.FromActor(enemy), false);
			var isValid = ValidateOrder.ValidateTargetVisibility(null, tank, order.Target, order.OrderString);
			Assert.That(isValid, Is.True, "Legitimate close-range combat within 2 cells in explored fog must be permitted.");
		}

		[TestCase(TestName = "A submerged submarine with Cloak and without allied detectors is rejected")]
		public void TestSubmergedSubmarineConcealedWithoutDetectorRejected()
		{
			var player1 = CreateTestPlayer("Player1", 1);
			var player2 = CreateTestPlayer("Player2", 2);
			SetEnemies(player1, player2);

			var tank = CreateTestActor(player1, new CPos(10, 10), isCombatUnit: true);
			// Submerged submarine 1 cell away, but cloaked/submerged (IVisibilityModifier returns false)
			var submarine = CreateTestActor(player2, new CPos(11, 10), isCombatUnit: true, isStealthed: true, isVisible: false);

			var order = new Order("Attack", tank, Target.FromActor(submarine), false);
			var isValid = ValidateOrder.ValidateTargetVisibility(null, tank, order.Target, order.OrderString);
			Assert.That(isValid, Is.False, "Submerged submarine concealed from player must be rejected even at 1-cell distance.");
		}

		[TestCase(TestName = "A submerged submarine revealed by an allied detector is permitted")]
		public void TestSubmergedSubmarineDetectedByAlliedDetectorAllowed()
		{
			var player1 = CreateTestPlayer("Player1", 1);
			var player2 = CreateTestPlayer("Player2", 2);
			SetEnemies(player1, player2);

			var tank = CreateTestActor(player1, new CPos(10, 10), isCombatUnit: true);
			// Submarine detected by allied detector (IVisibilityModifier returns true), and in line of sight (isVisible: true)
			var submarine = CreateTestActor(player2, new CPos(12, 10), isCombatUnit: true, isStealthed: false, isVisible: true);

			var order = new Order("Attack", tank, Target.FromActor(submarine), false);
			var isValid = ValidateOrder.ValidateTargetVisibility(null, tank, order.Target, order.OrderString);
			Assert.That(isValid, Is.True, "Submerged submarine detected by detector must be valid target.");
		}

		[TestCase(TestName = "An ordinary human player cannot spoof bot exemptions to target hidden units")]
		public void TestOrdinaryPlayerCannotSpoofBotExemption()
		{
			var humanPlayer = CreateTestPlayer("HumanPlayer", 1, isBot: false);
			var enemy = CreateTestPlayer("Enemy", 2);
			SetEnemies(humanPlayer, enemy);

			var humanUnit = CreateTestActor(humanPlayer, new CPos(10, 10));
			// Distant hidden enemy in fog
			var hiddenEnemy = CreateTestActor(enemy, new CPos(50, 50), isVisible: false);

			var order = new Order("Attack", humanUnit, Target.FromActor(hiddenEnemy), false);

			var orderManager = new OrderManager(new EchoConnection());
			orderManager.LobbyInfo.Clients = new List<Session.Client>
			{
				new() { Index = 1, Name = "HumanPlayer", Bot = null, BotControllerClientIndex = -1 }
			};

			var validator = new ValidateOrder();
			// Human client 1 sends order for humanUnit: IsBot is false, so it must not be exempted
			var result = validator.OrderValidation(orderManager, null, 1, order);
			Assert.That(result, Is.False, "Human player must not bypass visibility validation.");
		}
	}
}
