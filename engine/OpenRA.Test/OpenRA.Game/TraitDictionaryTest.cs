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
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class TraitDictionaryTest
	{
		sealed class Marker
		{
			public readonly int Value;
			public Marker(int value) { Value = value; }
		}

		sealed class Disposing : INotifyActorDisposing
		{
			readonly Action<Actor> inspect;
			public Disposing(Action<Actor> inspect) { this.inspect = inspect; }
			void INotifyActorDisposing.Disposing(Actor self) { inspect(self); }
		}

		sealed class Fixture
		{
			public readonly World World = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			public readonly Queue<Action<World>> FrameEnd = new();

			static FieldInfo Field(Type type, string name) =>
				type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

			public Fixture()
			{
				var dictionary = Field(typeof(World), "TraitDict");
				dictionary.SetValue(World, Activator.CreateInstance(dictionary.FieldType, true));
				Field(typeof(World), "frameEndActions").SetValue(World, FrameEnd);
			}

			public Actor Actor(uint id)
			{
				var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
				Field(typeof(Actor), "ActorID").SetValue(actor, id);
				Field(typeof(Actor), "World").SetValue(actor, World);
				Field(typeof(Actor), "Info").SetValue(actor, new ActorInfo("trait-test"));
				return actor;
			}
		}

		[Test]
		public void TraitQueriesKeepActorOrderAndRegistrationOrder()
		{
			var f = new Fixture();
			var late = f.Actor(30);
			var middle = f.Actor(20);
			var early = f.Actor(10);
			late.AddTrait(new Marker(30));
			middle.AddTrait(new Marker(21));
			middle.AddTrait(new Marker(20));

			var seen = new List<int>();
			var registered = false;
			f.World.ApplyToActorsWithTrait<Marker>((_, trait) =>
			{
				seen.Add(trait.Value);
				if (registered)
					return;

				registered = true;
				early.AddTrait(new Marker(10));
			});

			Assert.That(seen, Is.EqualTo(new[] { 21, 21, 20, 30 }));
			Assert.That(f.World.ActorsWithTrait<Marker>().Select(p => p.Trait.Value), Is.EqualTo(new[] { 10, 21, 20, 30 }));
			Assert.That(middle.TraitsImplementing<Marker>().Select(t => t.Value), Is.EqualTo(new[] { 21, 20 }));
			Assert.That(f.World.ActorsHavingTrait<Marker>(t => t.Value % 10 == 0), Is.EqualTo(new[] { early, middle, late }));
			Assert.Throws<InvalidOperationException>(() => middle.TraitOrDefault<Marker>());
		}

		[Test]
		public void TraitRecordsStayAvailableThroughDisposingCallbacks()
		{
			var f = new Fixture();
			var removed = f.Actor(20);
			var survivor = f.Actor(30);
			var repeated = new Marker(5);
			removed.AddTrait(repeated);
			removed.AddTrait(repeated);
			survivor.AddTrait(new Marker(6));
			var callbacks = 0;
			var held = removed.TraitsImplementing<Marker>();
			removed.AddTrait(new Disposing(self =>
			{
				callbacks++;
				Assert.That(self.Disposed, Is.False);
				Assert.That(held, Is.EqualTo(new[] { repeated, repeated }));
				Assert.That(f.World.ActorsHavingTrait<Marker>(), Is.EqualTo(new[] { removed, survivor }));
			}));

			removed.Dispose();
			Assert.That(held, Is.EqualTo(new[] { repeated, repeated }));
			f.FrameEnd.Dequeue()(f.World);
			Assert.That(callbacks, Is.EqualTo(1));
			Assert.That(removed.Disposed, Is.True);
			Assert.That(held, Is.Empty);
			Assert.That(f.World.ActorsHavingTrait<Marker>(), Is.EqualTo(new[] { survivor }));
			Assert.Throws<InvalidOperationException>(() => removed.TraitOrDefault<Marker>());
		}
	}
}
