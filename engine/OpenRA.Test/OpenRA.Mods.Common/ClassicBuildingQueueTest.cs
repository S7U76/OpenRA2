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
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class ClassicBuildingQueueTest
	{
		static T Empty<T>() { return (T)RuntimeHelpers.GetUninitializedObject(typeof(T)); }

		static void Set(object target, string name, object value)
		{
			for (var type = target.GetType(); type != null; type = type.BaseType)
			{
				var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				if (field == null)
					continue;
				field.SetValue(target, value);
				return;
			}

			throw new MissingFieldException(name);
		}

		sealed class TestQueue : ClassicProductionQueue
		{
			public TestQueue(ActorInitializer init, ClassicProductionQueueInfo info) : base(init, info) { }
			public void Advance() { TickInner(Actor, false); }
		}

		sealed class Fixture
		{
			public readonly World World = Empty<World>();
			public readonly Actor PlayerActor = Empty<Actor>();
			public readonly ActorInfo First;
			public readonly ActorInfo Other;
			public readonly TestQueue Queue;
			public readonly PlayerResources Resources = Empty<PlayerResources>();

			public Fixture(string type, int limit = 1)
			{
				Set(World, "TraitDict", Activator.CreateInstance(typeof(World).Assembly.GetType("OpenRA.TraitDictionary"), true));
				Set(World, "frameEndActions", new Queue<Action<World>>());
				var owner = Empty<Player>();
				Set(owner, "<World>k__BackingField", World);
				Set(owner, "Faction", new FactionInfo());
				Set(owner, "PlayerActor", PlayerActor);
				Set(PlayerActor, "World", World);
				Set(PlayerActor, "ActorID", 1u);
				Set(PlayerActor, "Info", new ActorInfo("player"));
				Set(PlayerActor, "<Owner>k__BackingField", owner);
				var buildable = new BuildableInfo();
				buildable.Queue.Add(type);
				buildable.Queue.Add("Support");
				Set(buildable, "BuildDuration", 4);
				Set(buildable, "BuildDurationModifier", 100);
				var valued = new ValuedInfo();
				Set(valued, "Cost", 100);
				First = new ActorInfo("first", buildable, new BuildingInfo(), valued);
				Other = new ActorInfo("other", buildable, new BuildingInfo(), valued);
				var rules = Empty<Ruleset>();
				Set(rules, "Actors", new ActorInfoDictionary(new Dictionary<string, ActorInfo>
				{
					{ First.Name, First }, { Other.Name, Other }
				}));
				var map = Empty<Map>();
				Set(map, "<Rules>k__BackingField", rules);
				Set(World, "Map", map);
				Resources.Cash = 1000;
				PlayerActor.AddTrait(Resources);
				PlayerActor.AddTrait(new DeveloperMode(new DeveloperModeInfo()));
				var tech = new TechTree(new ActorInitializer(PlayerActor, new TypeDictionary()));
				PlayerActor.AddTrait(tech);
				Queue = AddQueue(type, limit);
				tech.Update();
			}

			public TestQueue AddQueue(string type, int limit = 1)
			{
				var info = new ClassicProductionQueueInfo();
				Set(info, "Type", type);
				Set(info, "QueueLimit", limit);
				var queue = new TestQueue(new ActorInitializer(PlayerActor, new TypeDictionary()), info);
				PlayerActor.AddTrait(queue);
				((INotifyCreated)queue).Created(PlayerActor);
				PlayerActor.Trait<TechTree>().Update();
				return queue;
			}

			public void Start(ActorInfo actor, int count = 1)
			{
				Queue.ResolveOrder(PlayerActor, Order.StartProduction(PlayerActor, actor.Name, count));
			}

			public void Finish()
			{
				for (var i = 0; i < 4; i++)
					Queue.Advance();
			}
		}

		[TestCase("Building")]
		[TestCase("Support")]
		public void OneItemBlocksOtherOrdersThroughReadyUntilPlacement(string type)
		{
			var f = new Fixture(type);
			f.Start(f.First, 5);
			Assert.That(f.Queue.AllQueued().Count(), Is.EqualTo(1), "Shift batches must still admit only one item.");
			Assert.That(f.Queue.CanQueue(f.Other, out _, out _), Is.False);
			f.Start(f.Other);
			Assert.That(f.Queue.CurrentItem().Item, Is.EqualTo(f.First.Name));
			Assert.That(f.Queue.AllQueued().Count(), Is.EqualTo(1));
			f.Queue.ResolveOrder(f.PlayerActor, Order.PauseProduction(f.PlayerActor, f.First.Name, true));
			Assert.That(f.Queue.CanQueue(f.Other, out _, out _), Is.False, "Pausing does not release the tab.");
			f.Queue.ResolveOrder(f.PlayerActor, Order.PauseProduction(f.PlayerActor, f.First.Name, false));
			f.Finish();
			var ready = f.Queue.CurrentItem();
			Assert.That(ready.Done, Is.True);
			Assert.That(ready.TotalTime, Is.EqualTo(4));
			Assert.That(f.Resources.Cash, Is.EqualTo(900));
			Assert.That(f.Queue.CanQueue(f.Other, out _, out _), Is.False, "Ready retains the queue slot.");
			f.Start(f.Other);
			Assert.That(f.Queue.CurrentItem(), Is.SameAs(ready));
			// PlaceBuilding calls EndProduction only after a successful placement.
			f.Queue.EndProduction(ready);
			Assert.That(f.Queue.AllQueued(), Is.Empty);
			Assert.That(f.Queue.CanQueue(f.Other, out _, out _), Is.True);
			f.Start(f.Other);
			Assert.That(f.Queue.CurrentItem().Item, Is.EqualTo(f.Other.Name));
		}

		[TestCase("Building", false)]
		[TestCase("Building", true)]
		[TestCase("Support", false)]
		[TestCase("Support", true)]
		public void CancelReleasesBothBuildingAndReadyItems(string type, bool ready)
		{
			var f = new Fixture(type);
			f.Start(f.First);
			if (ready)
				f.Finish();
			else
				f.Queue.Advance();
			f.Queue.ResolveOrder(f.PlayerActor, Order.CancelProduction(f.PlayerActor, f.First.Name, 1));
			Assert.That(f.Queue.AllQueued(), Is.Empty);
			Assert.That(f.Queue.CanQueue(f.Other, out _, out _), Is.True);
			Assert.That(f.Resources.Cash, Is.EqualTo(1000));
		}

		[TestCase("Building")]
		[TestCase("Support")]
		public void AutomaticQueueRemovalReleasesTheTab(string type)
		{
			var f = new Fixture(type);
			f.Start(f.First);
			f.Queue.PrerequisitesUnavailable(f.First.Name);
			f.Queue.Advance();
			Assert.That(f.Queue.AllQueued(), Is.Empty);
			Assert.That(f.Queue.CanQueue(f.Other, out _, out _), Is.True);
		}

		[Test]
		public void BuildingAndDefenseQueuesRemainIndependent()
		{
			var f = new Fixture("Building");
			var defense = f.AddQueue("Support");
			f.Start(f.First);
			Assert.That(f.Queue.CanQueue(f.Other, out _, out _), Is.False);
			Assert.That(defense.CanQueue(f.Other, out _, out _), Is.True);
			defense.ResolveOrder(f.PlayerActor, Order.StartProduction(f.PlayerActor, f.Other.Name, 1));
			Assert.That(defense.AllQueued().Count(), Is.EqualTo(1));
			Assert.That(f.Queue.AllQueued().Count(), Is.EqualTo(1));
		}

		[TestCase("Infantry", 60)]
		[TestCase("Vehicle", 60)]
		[TestCase("Aircraft", 0)]
		[TestCase("Ship", 0)]
		public void OtherQueueLimitsStillAllowMultipleItems(string type, int limit)
		{
			var f = new Fixture(type, limit);
			f.Start(f.First, 5);
			Assert.That(f.Queue.AllQueued().Count(), Is.EqualTo(5));
			Assert.That(f.Queue.CanQueue(f.Other, out _, out _), Is.True);
		}
	}
}
