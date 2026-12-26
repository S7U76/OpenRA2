#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License as
 * published by the Free Software Foundation, either version 3 of the
 * License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Effects;
using OpenRA.Graphics;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public sealed class SyncShroudParityTest
	{
		const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
		static readonly PropertyInfo ActorHashes = typeof(Actor).GetProperty("SyncHashes", InstanceFields);
		static readonly Type ActorHashEntry = ActorHashes.PropertyType.GetElementType();
		static readonly MethodInfo HashActorEntry = ActorHashEntry.GetMethod("Hash");
		static readonly Func<ISync, int> HashTrait = (Func<ISync, int>)typeof(Sync)
			.GetMethod("Hash", BindingFlags.Static | BindingFlags.NonPublic).CreateDelegate(typeof(Func<ISync, int>));

		static T Empty<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
		static void Set(object obj, string field, object value) => obj.GetType().GetField(field, InstanceFields).SetValue(obj, value);

		sealed class Component : ISync
		{
			[Sync]
			public int Value;
		}

		sealed class Projectile : IEffect, ISync
		{
			[Sync]
			public int Age;

			void IEffect.Tick(World world) => Age++;
			IEnumerable<IRenderable> IEffect.Render(WorldRenderer r) => Array.Empty<IRenderable>();
		}

		sealed class ScriptedOrders : IResolveOrder
		{
			readonly Action<Order> apply;
			public ScriptedOrders(Action<Order> apply) { this.apply = apply; }
			void IResolveOrder.ResolveOrder(Actor self, Order order) => apply(order);
		}

		sealed class Fixture
		{
			public readonly World World = Empty<World>();
			public readonly Player Player = Empty<Player>();
			public readonly Actor PlayerActor;
			public readonly Shroud Shroud;
			public readonly List<PPos> Events = new();

			public Fixture(int width)
			{
				var map = Empty<Map>();
				var grid = new MapGrid(new MiniYaml("", MiniYaml.FromString("Type: RectangularIsometric")));
				Set(map, "Grid", grid);
				Set(map, "<MapSize>k__BackingField", new int2(width, 5));
				Set(map, "Bounds", new Rectangle(1, 1, width - 2, 3));
				Set(World, "Map", map);
				Set(World, "actors", new Dictionary<uint, Actor>());
				Set(World, "actorList", new List<Actor>());
				var dictionary = typeof(World).GetField("TraitDict", InstanceFields);
				dictionary.SetValue(World, Activator.CreateInstance(dictionary.FieldType, true));
				Set(World, "effects", new List<IEffect>());
				Set(World, "unpartitionedEffects", new List<IEffect>());
				Set(World, "syncedEffects", new List<ISync>());
				Set(World, "SharedRandom", new MersenneTwister(1006));
				Set(World, "ActorAdded", (Action<Actor>)(_ => { }));
				Set(World, "ActorRemoved", (Action<Actor>)(_ => { }));
				World.Players = new[] { Player };
				Set(Player, "unlockRenderPlayer", Array.Empty<IUnlocksRenderPlayer>());

				PlayerActor = NewActor(4);
				Set(Player, "PlayerActor", PlayerActor);
				Shroud = new Shroud(PlayerActor, new ShroudInfo());
				Set(Shroud, "fogEnabled", true);
				SetHashes(PlayerActor, new ISync[] { Shroud });
			}

			public Actor NewActor(uint id, params ISync[] traits)
			{
				var actor = Empty<Actor>();
				Set(actor, "ActorID", id);
				Set(actor, "World", World);
				Set(actor, "<Owner>k__BackingField", Player);
				SetHashes(actor, traits);
				return actor;
			}

			static void SetHashes(Actor actor, ISync[] traits)
			{
				var entries = Array.CreateInstance(ActorHashEntry, traits.Length);
				for (var i = 0; i < traits.Length; i++)
				{
					actor.AddTrait(traits[i]);
					entries.SetValue(Activator.CreateInstance(ActorHashEntry, traits[i]), i);
				}

				Set(actor, "<SyncHashes>k__BackingField", entries);
			}

			public void TickShroud(int tick)
			{
				Set(World, "<WorldTick>k__BackingField", tick);
				((ITick)Shroud).Tick(PlayerActor);
			}
		}

		static int LegacySyncHash(World world)
		{
			var n = 0;
			var ret = 0;
			foreach (var actor in world.Actors)
				ret += n++ * (int)(1 + actor.ActorID) * Sync.HashActor(actor);

			foreach (var actor in world.ActorsHavingTrait<ISync>())
				foreach (var syncHash in (Array)ActorHashes.GetValue(actor))
					ret += n++ * (int)(1 + actor.ActorID) * (int)HashActorEntry.Invoke(syncHash, null);

			foreach (var effect in world.SyncedEffects)
				ret += n++ * HashTrait(effect);

			ret += world.SharedRandom.Last;
			foreach (var player in world.Players)
				if (player.UnlockedRenderPlayer)
					ret += Sync.HashPlayer(player);

			return ret;
		}

		[TestCase(0, 19)]
		[TestCase(48, 67)]
		[TestCase(512, 250)]
		public void WorldHashMatchesPreviousCalculationOnEveryTick(int initialActors, int width)
		{
			var f = new Fixture(width);
			var world = f.World;
			var component = new Component();
			var companion = new Component();
			var projectile = new Projectile();
			var secondProjectile = new Projectile();
			var tick = 0;
			void Compare(string point)
			{
				var expected = LegacySyncHash(world);
				var actual = world.SyncHash();
				Assert.That(actual, Is.EqualTo(expected),
					$"Actor count {initialActors}, tick {tick}, {point}. Old 0x{expected:X8}, current 0x{actual:X8}.");
			}

			world.ActorAdded += _ => Compare("inside ActorAdded");
			world.ActorRemoved += _ => Compare("inside ActorRemoved");
			f.Shroud.OnShroudChanged += f.Events.Add;
			for (var i = initialActors; i > 0; i--)
				world.Add(f.NewActor(0x18000u + (uint)i * 131));

			world.Add(projectile);
			var churn = f.NewActor(0x15001, component, companion);
			var previousSource = new object();
			var concurrentChanges = 0;
			var orders = new ScriptedOrders(order =>
			{
				var step = (int)order.ExtraData;
				if (step % 4 == 1)
				{
					world.Remove(churn);
					churn = f.NewActor(0x12000u + (uint)step * 17);
					world.Add(churn);
					f.Shroud.RemoveSource(previousSource);
					previousSource = new object();
					f.Shroud.AddSource(previousSource, Shroud.SourceType.Visibility,
						new[] { new PPos(width - 1, 2), new PPos(step % (width - 2) + 1, 1) });
				}

				if (step % 8 is 3 or 4)
					f.Shroud.Disabled = step % 8 == 3;

				if (step % 9 == 3)
					world.Add(secondProjectile);
				else if (step % 9 == 4)
					world.Remove(secondProjectile);
			});
			Set(f.PlayerActor, "resolveOrders", new IResolveOrder[] { orders });
			Compare("initial");
			world.Add(churn);
			for (tick = 1; tick <= 72; tick++)
			{
				f.Events.Clear();
				f.PlayerActor.ResolveOrder(new Order("ParityTick", f.PlayerActor, false) { ExtraData = (uint)tick });
				component.Value = world.SharedRandom.Next();
				companion.Value = tick * -71;
				((IEffect)projectile).Tick(world);
				((IEffect)secondProjectile).Tick(world);
				f.Player.WinState = tick % 7 == 0 ? WinState.Won : WinState.Undefined;
				f.TickShroud(tick);
				Compare("after shroud and actor updates");
				Compare("repeated without membership changes");

				if (tick % 4 == 1 && f.Events.Count > 0)
					concurrentChanges++;
			}

			Assert.That(concurrentChanges, Is.EqualTo(18));
		}

		[Test]
		public void ShroudVisitsNewBitsInOrderAndDefersBitsBehindTheCursor()
		{
			var f = new Fixture(67);
			var start = new PPos(7, 0);
			var earlier = new PPos(3, 0);
			var sameWord = new PPos(63, 0);
			var nextWord = new PPos(64, 0);
			var tail = new PPos(66, 4);
			f.Shroud.OnShroudChanged += cell =>
			{
				f.Events.Add(cell);
				if (cell == start)
					f.Shroud.AddSource(new object(), Shroud.SourceType.Visibility, new[] { earlier, nextWord, sameWord });
			};
			f.Shroud.AddSource(new object(), Shroud.SourceType.Visibility, new[] { tail, start, tail });
			f.TickShroud(1);
			Assert.That(f.Events, Is.EqualTo(new[] { start, sameWord, nextWord, tail }));
			Assert.That(f.Shroud.IsVisible(earlier), Is.False);
			Assert.That(f.Shroud.Hash, Is.EqualTo(Sync.HashPlayer(f.Player) + 1));
			f.Events.Clear();
			f.TickShroud(2);
			Assert.That(f.Events, Is.EqualTo(new[] { earlier }));
			Assert.That(f.Shroud.IsVisible(earlier), Is.True);
			Assert.That(f.Shroud.Hash, Is.EqualTo(Sync.HashPlayer(f.Player) + 2));
		}

		[Test]
		public void ShroudFullScanStartsAtTheNextCellWhenDisabledDuringNotification()
		{
			const int Width = 67;
			var f = new Fixture(Width);
			var start = new PPos(2, 0);
			f.Shroud.AddSource(new object(), Shroud.SourceType.Visibility, new[] { start });
			f.TickShroud(1);
			Assert.That(f.Shroud.Hash, Is.Zero);

			f.Shroud.OnShroudChanged += cell =>
			{
				f.Events.Add(cell);
				if (cell == start)
					f.Shroud.Disabled = true;
			};
			f.Shroud.ExploreProjectedCells(new[] { new PPos(66, 4) });
			f.TickShroud(2);
			var expected = Enumerable.Range(2, Width * 5 - 2).Select(index => new PPos(index % Width, index / Width));
			Assert.That(f.Events, Is.EqualTo(expected));
			Assert.That(f.Shroud.Hash, Is.EqualTo(Sync.HashPlayer(f.Player) + 2));
		}
	}
}
