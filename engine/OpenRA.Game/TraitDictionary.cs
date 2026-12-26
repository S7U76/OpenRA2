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
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA
{
	public interface ITraitVisitor<in T>
	{
		bool Visit(T trait);
	}

	/// <summary>
	/// Provides efficient ways to query a set of actors by their traits.
	/// </summary>
	sealed class TraitDictionary
	{
		static readonly Func<Type, ITraitContainer> CreateTraitContainer = t =>
			(ITraitContainer)typeof(TraitContainer<>).MakeGenericType(t).GetConstructor(Type.EmptyTypes).Invoke(null);

		readonly Dictionary<Type, ITraitContainer> traits = new();
		readonly Dictionary<uint, List<ITraitContainer>> actorContainers = new();

		ITraitContainer InnerGet(Type t)
		{
			return traits.GetOrAdd(t, CreateTraitContainer);
		}

		TraitContainer<T> InnerGet<T>()
		{
			return (TraitContainer<T>)InnerGet(typeof(T));
		}

		public void PrintReport()
		{
			Log.AddChannel("traitreport", "traitreport.log");
			foreach (var t in traits.OrderByDescending(t => t.Value.Queries).TakeWhile(t => t.Value.Queries > 0))
				Log.Write("traitreport", $"{t.Key.Name}: {t.Value.Queries}");
		}

		public void AddTrait(Actor actor, object val)
		{
			var t = val.GetType();
			if (!actorContainers.TryGetValue(actor.ActorID, out var containers))
				actorContainers.Add(actor.ActorID, containers = new List<ITraitContainer>());

			foreach (var i in t.GetInterfaces())
				InnerAdd(actor, i, val, containers);
			foreach (var tt in t.BaseTypes())
				InnerAdd(actor, tt, val, containers);
		}

		void InnerAdd(Actor actor, Type t, object val, List<ITraitContainer> containers)
		{
			var container = InnerGet(t);
			if (container.Add(actor, val))
				containers.Add(container);
		}

		static void CheckDestroyed(Actor actor)
		{
			if (actor.Disposed)
				throw new InvalidOperationException($"Attempted to get trait from destroyed object ({actor})");
		}

		public T Get<T>(Actor actor)
		{
			CheckDestroyed(actor);
			return InnerGet<T>().Get(actor);
		}

		public T GetOrDefault<T>(Actor actor)
		{
			CheckDestroyed(actor);
			return InnerGet<T>().GetOrDefault(actor);
		}

		public IEnumerable<T> WithInterface<T>(Actor actor)
		{
			CheckDestroyed(actor);
			return InnerGet<T>().GetMultiple(actor.ActorID);
		}

		public void ApplyTo<T, TState>(Actor actor, TState state, Action<T, TState> action)
		{
			CheckDestroyed(actor);
			if (traits.TryGetValue(typeof(T), out var container))
				((TraitContainer<T>)container).ApplyTo(actor.ActorID, state, action);
		}

		public void VisitTraits<T, TVisitor>(Actor actor, ref TVisitor visitor)
			where TVisitor : struct, ITraitVisitor<T>
		{
			CheckDestroyed(actor);
			if (traits.TryGetValue(typeof(T), out var container))
				((TraitContainer<T>)container).Visit(actor.ActorID, ref visitor);
		}

		public bool HasAny<T>()
		{
			return traits.TryGetValue(typeof(T), out var container) && container.HasAny;
		}

		public IEnumerable<TraitPair<T>> ActorsWithTrait<T>()
		{
			return InnerGet<T>().All();
		}

		public IEnumerable<Actor> ActorsHavingTrait<T>()
		{
			return InnerGet<T>().Actors();
		}

		public IEnumerable<Actor> ActorsHavingTrait<T>(Func<T, bool> predicate)
		{
			return InnerGet<T>().Actors(predicate);
		}

		public void RemoveActor(Actor a)
		{
			if (!actorContainers.Remove(a.ActorID, out var containers))
				return;

			foreach (var container in containers)
				container.RemoveActor(a.ActorID);
		}

		public void ApplyToActorsWithTrait<T>(Action<Actor, T> action)
		{
			InnerGet<T>().ApplyToAll(action);
		}

		public void ApplyToActorsWithTraitTimed<T>(Action<Actor, T> action, string text)
		{
			InnerGet<T>().ApplyToAllTimed(action, text);
		}

		public void TickAll()
		{
			var container = InnerGet<ITick>();
			var start = PerfTickLogger.GetTimestamp();
			if (start == PerfTickLogger.TimestampDisabled)
				container.TickAllFast();
			else
				container.ApplyToAllTimed((actor, trait) => trait.Tick(actor), "Trait");
		}

		interface ITraitContainer
		{
			bool Add(Actor actor, object trait);
			void RemoveActor(uint actor);

			int Queries { get; }
			bool HasAny { get; }
		}

		sealed class TraitContainer<T> : ITraitContainer
		{
			sealed class ActorTraits
			{
				public readonly Actor Actor;
				readonly T first;
				List<T> additional;

				public ActorTraits Previous;
				public ActorTraits Next;

				public ActorTraits(Actor actor, T trait)
				{
					Actor = actor;
					first = trait;
				}

				public int Count => 1 + (additional?.Count ?? 0);
				public T this[int index] => index == 0 ? first : additional[index - 1];
				public void Add(T trait) => (additional ??= new List<T>()).Add(trait);
			}

			// The lookup enforces one entry per ActorID, and the links preserve ActorID order.
			readonly Dictionary<uint, ActorTraits> actors = new();
			ActorTraits first, last;
			int version;
			(Actor Actor, ITick Trait, int TraitIndex)[] tickCache;
			int tickCacheVersion = -1;

			public int Queries { get; private set; }
			public bool HasAny => actors.Count > 0;

			public bool Add(Actor actor, object trait)
			{
				version++;
				if (actors.TryGetValue(actor.ActorID, out var existing))
				{
					existing.Add((T)trait);
					return false;
				}

				var entry = new ActorTraits(actor, (T)trait);
				var previous = last;
				while (previous != null && previous.Actor.ActorID > actor.ActorID)
					previous = previous.Previous;

				entry.Previous = previous;
				if (previous == null)
				{
					entry.Next = first;
					first = entry;
				}
				else
				{
					entry.Next = previous.Next;
					previous.Next = entry;
				}

				if (entry.Next == null)
					last = entry;
				else
					entry.Next.Previous = entry;

				actors.Add(actor.ActorID, entry);
				return true;
			}

			public T Get(Actor actor)
			{
				var result = GetOrDefault(actor);
				if (result == null)
					throw new InvalidOperationException($"Actor {actor.Info.Name} does not have trait of type `{typeof(T)}`");

				return result;
			}

			public T GetOrDefault(Actor actor)
			{
				++Queries;
				if (!actors.TryGetValue(actor.ActorID, out var entry) || entry.Actor != actor)
					return default;

				if (entry.Count > 1)
					throw new InvalidOperationException($"Actor {actor.Info.Name} has multiple traits of type `{typeof(T)}`");

				return entry[0];
			}

			public IEnumerable<T> GetMultiple(uint actor)
			{
				// PERF: Custom enumerator for efficiency - using `yield` is slower.
				++Queries;
				if (actors.Count == 0 || !actors.ContainsKey(actor))
					return Array.Empty<T>();

				return new MultipleEnumerable(this, actor);
			}

			public void ApplyTo<TState>(uint actor, TState state, Action<T, TState> action)
			{
				++Queries;
				if (!actors.TryGetValue(actor, out var entry))
					return;

				var count = entry.Count;
				for (var i = 0; i < count; i++)
					action(entry[i], state);
			}

			public void Visit<TVisitor>(uint actor, ref TVisitor visitor)
				where TVisitor : struct, ITraitVisitor<T>
			{
				++Queries;
				if (!actors.TryGetValue(actor, out var entry))
					return;

				var count = entry.Count;
				for (var i = 0; i < count; i++)
					if (!visitor.Visit(entry[i]))
						return;
			}

			sealed class MultipleEnumerable : IEnumerable<T>
			{
				readonly TraitContainer<T> container;
				readonly uint actor;
				public MultipleEnumerable(TraitContainer<T> container, uint actor) { this.container = container; this.actor = actor; }
				public IEnumerator<T> GetEnumerator() { return new MultipleEnumerator(container, actor); }
				System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() { return GetEnumerator(); }
			}

			struct MultipleEnumerator : IEnumerator<T>
			{
				readonly TraitContainer<T> container;
				readonly uint actor;
				ActorTraits entry;
				int index, version;

				public MultipleEnumerator(TraitContainer<T> container, uint actor)
					: this()
				{
					this.container = container;
					this.actor = actor;
					Reset();
				}

				public void Reset()
				{
					index = -1;
					Refresh();
				}

				void Refresh()
				{
					version = container.version;
					container.actors.TryGetValue(actor, out entry);
				}

				public bool MoveNext()
				{
					if (version != container.version)
						Refresh();

					return ++index < (entry?.Count ?? 0);
				}

				public T Current => entry[index];
				object System.Collections.IEnumerator.Current => Current;
				public void Dispose() { }
			}

			public IEnumerable<TraitPair<T>> All()
			{
				// PERF: Custom enumerator for efficiency - using `yield` is slower.
				++Queries;
				return new AllEnumerable(this);
			}

			public IEnumerable<Actor> Actors()
			{
				++Queries;
				Actor last = null;
				var entries = new AllEnumerator(this);
				while (entries.MoveNext())
				{
					var current = entries.Current.Actor;
					if (current == last)
						continue;

					yield return current;
					last = current;
				}
			}

			public IEnumerable<Actor> Actors(Func<T, bool> predicate)
			{
				++Queries;
				Actor last = null;

				var entries = new AllEnumerator(this);
				while (entries.MoveNext())
				{
					var pair = entries.Current;
					if (pair.Actor == last || !predicate(pair.Trait))
						continue;

					yield return pair.Actor;
					last = pair.Actor;
				}
			}

			readonly struct AllEnumerable : IEnumerable<TraitPair<T>>
			{
				readonly TraitContainer<T> container;
				public AllEnumerable(TraitContainer<T> container) { this.container = container; }
				public IEnumerator<TraitPair<T>> GetEnumerator() { return new AllEnumerator(container); }
				System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() { return GetEnumerator(); }
			}

			struct AllEnumerator : IEnumerator<TraitPair<T>>
			{
				readonly TraitContainer<T> container;
				ActorTraits entry;
				int index, offset, version;

				public AllEnumerator(TraitContainer<T> container)
					: this()
				{
					this.container = container;
					Reset();
				}

				public void Reset()
				{
					index = -1;
					entry = null;
				}

				void Seek()
				{
					// A callback can register traits while this traversal is in progress.
					// Resume at the same flat index that it would have used before the mutation.
					version = container.version;
					entry = container.first;
					offset = index;
					while (entry != null && offset >= entry.Count)
					{
						offset -= entry.Count;
						entry = entry.Next;
					}
				}

				public bool MoveNext()
				{
					if (++index == 0 || version != container.version)
						Seek();
					else if (entry != null && ++offset == entry.Count)
					{
						entry = entry.Next;
						offset = 0;
					}

					return entry != null;
				}

				public TraitPair<T> Current
				{
					get
					{
						if (version != container.version)
							Seek();

						return new TraitPair<T>(entry.Actor, entry[offset]);
					}
				}

				object System.Collections.IEnumerator.Current => Current;
				public void Dispose() { }
			}

			public void RemoveActor(uint actor)
			{
				if (!actors.Remove(actor, out var entry))
					return;

				version++;
				if (entry.Previous == null)
					first = entry.Next;
				else
					entry.Previous.Next = entry.Next;

				if (entry.Next == null)
					last = entry.Previous;
				else
					entry.Next.Previous = entry.Previous;

				entry.Previous = entry.Next = null;
			}

			public void ApplyToAll(Action<Actor, T> action)
			{
				var entries = new AllEnumerator(this);
				while (entries.MoveNext())
				{
					var pair = entries.Current;
					action(pair.Actor, pair.Trait);
				}
			}

			void RebuildTickCache()
			{
				var total = 0;
				for (var node = first; node != null; node = node.Next)
					total += node.Count;

				if (tickCache == null || tickCache.Length != total)
					tickCache = total == 0 ? Array.Empty<(Actor, ITick, int)>() : new (Actor, ITick, int)[total];

				var idx = 0;
				for (var node = first; node != null; node = node.Next)
				{
					var actor = node.Actor;
					var count = node.Count;
					for (var i = 0; i < count; i++)
						tickCache[idx++] = (actor, (ITick)(object)node[i], i);
				}

				tickCacheVersion = version;
			}

			public void TickAllFast()
			{
				if (tickCacheVersion != version)
					RebuildTickCache();

				var cache = tickCache;
				var len = cache.Length;
				var capturedVersion = version;
				for (var idx = 0; idx < len; idx++)
				{
					var entry = cache[idx];
					entry.Trait.Tick(entry.Actor);
					if (version != capturedVersion)
					{
						TickAllResync(entry.Actor.ActorID, entry.TraitIndex + 1);
						return;
					}
				}
			}

			void TickAllResync(uint lastActorId, int startTraitIndex)
			{
				var capturedVersion = version;
				ActorTraits current;
				var startIndex = startTraitIndex;
				if (!actors.TryGetValue(lastActorId, out current))
				{
					current = first;
					while (current != null && current.Actor.ActorID <= lastActorId)
						current = current.Next;
					startIndex = 0;
				}

				while (current != null)
				{
					var actor = current.Actor;
					var count = current.Count;
					for (var i = startIndex; i < count; i++)
					{
						((ITick)(object)current[i]).Tick(actor);
						if (version != capturedVersion)
						{
							var actorId = actor.ActorID;
							capturedVersion = version;
							if (!actors.TryGetValue(actorId, out current))
							{
								current = first;
								while (current != null && current.Actor.ActorID <= actorId)
									current = current.Next;
								startIndex = 0;
								goto next_actor;
							}

							count = current.Count;
						}
					}

					current = current.Next;
					startIndex = 0;
				next_actor: ;
				}
			}

			public void ApplyToAllTimed(Action<Actor, T> action, string text)
			{
				var start = PerfTickLogger.GetTimestamp();
				if (start == PerfTickLogger.TimestampDisabled)
				{
					ApplyToAll(action);
					return;
				}

				var entries = new AllEnumerator(this);
				while (entries.MoveNext())
				{
					var pair = entries.Current;
					action(pair.Actor, pair.Trait);

					start = PerfTickLogger.LogLongTick(start, text, pair.Trait);
				}
			}
		}
	}
}
