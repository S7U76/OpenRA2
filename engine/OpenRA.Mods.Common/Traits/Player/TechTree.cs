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
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits
{
	[TraitLocation(SystemActors.Player)]
	[Desc("Manages build limits and pre-requisites.", " Attach this to the player actor.")]
	public class TechTreeInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new TechTree(init); }
	}

	public interface ITechTreeActorFilter
	{
		bool IsActorBlocked(string actorKey);
		bool IsActorDisabledOverrideUnlocked(string actorKey);
	}

	public class TechTree
	{
		readonly List<Watcher> watchers = new();
		Dictionary<string, int> cachedOwnedPrerequisites;
		ITechTreeActorFilter[] cachedFilters;

		public int Version { get; private set; }

		public TechTree(ActorInitializer init)
		{
			Owner = init.Self.Owner;
			init.World.ActorAdded += ActorChanged;
			init.World.ActorRemoved += ActorChanged;
		}

		public void ActorChanged(Actor a)
		{
			var bi = a.Info.TraitInfoOrDefault<BuildableInfo>();
			if (a.Owner == Owner && (a.Info.HasTraitInfo<ITechTreePrerequisiteInfo>() || (bi != null && bi.BuildLimit > 0)))
				Update();
		}

		public void Update()
		{
			var ownedPrerequisites = GatherOwnedPrerequisites(Owner);
			cachedOwnedPrerequisites = ownedPrerequisites;
			Version++;

			cachedFilters ??= Owner?.PlayerActor != null
				? Owner.PlayerActor.TraitsImplementing<ITechTreeActorFilter>().ToArray()
				: Array.Empty<ITechTreeActorFilter>();
			foreach (var w in watchers)
				w.Update(ownedPrerequisites, cachedFilters);
		}

		public void Add(string key, string[] prerequisites, int limit, ITechTreeElement tte)
		{
			watchers.Add(new Watcher(key, prerequisites, limit, tte));
		}

		public void Remove(string key)
		{
			watchers.RemoveAll(x => x.Key == key);
		}

		public void Remove(ITechTreeElement tte)
		{
			watchers.RemoveAll(x => x.RegisteredBy == tte);
		}

		public bool HasPrerequisites(IEnumerable<string> prerequisites)
		{
			var ownedPrereqs = cachedOwnedPrerequisites ??= GatherOwnedPrerequisites(Owner);
			foreach (var p in prerequisites)
			{
				var key = p.IndexOf('~') >= 0 ? p.Replace("~", "") : p;
				var inverted = key.StartsWith("!", StringComparison.Ordinal);
				if (inverted)
					key = key.Replace("!", "");

				if (inverted ^ !ownedPrereqs.ContainsKey(key))
					return false;
			}

			return true;
		}

		static Dictionary<string, int> GatherOwnedPrerequisites(Player player)
		{
			var ret = new Dictionary<string, int>();
			if (player == null)
				return ret;

			// Add all actors that provide prerequisites
			foreach (var b in player.World.ActorsWithTrait<ITechTreePrerequisite>())
			{
				if (b.Actor.Owner != player || !b.Actor.IsInWorld || b.Actor.IsDead)
					continue;

				foreach (var p in b.Trait.ProvidesPrerequisites)
				{
					// Ignore bogus prerequisites
					if (p == null)
						continue;

					ret.TryGetValue(p, out var count);
					ret[p] = count + 1;
				}
			}

			// Add buildables that have a build limit set and are not already in the list
			foreach (var buildable in player.World.ActorsWithTrait<Buildable>())
			{
				if (buildable.Actor.Owner != player || !buildable.Actor.IsInWorld || buildable.Actor.IsDead)
					continue;

				var name = buildable.Actor.Info.Name;
				if (ret.ContainsKey(name) || buildable.Actor.Info.TraitInfo<BuildableInfo>().BuildLimit <= 0)
					continue;

				ret.TryGetValue(name, out var count);
				ret[name] = count + 1;
			}

			return ret;
		}

		public Player Owner { get; }

		sealed class Watcher
		{
			public readonly string Key;
			public ITechTreeElement RegisteredBy { get; }

			// Strings may be either actor type, or "alternate name" key
			readonly string[] prerequisites;
			bool hasPrerequisites;
			readonly int limit;
			bool hidden;
			bool initialized = false;

			public Watcher(string key, string[] prerequisites, int limit, ITechTreeElement watcher)
			{
				Key = key;
				this.prerequisites = prerequisites;
				RegisteredBy = watcher;
				hasPrerequisites = false;
				this.limit = limit;
				hidden = false;
			}

			bool HasPrerequisites(Dictionary<string, int> ownedPrerequisites, bool ignoreDisabled)
			{
				// PERF: Avoid LINQ.
				foreach (var prereq in prerequisites)
				{
					var withoutTilde = prereq.Replace("~", "");
					if (ignoreDisabled && withoutTilde.Equals("disabled", StringComparison.OrdinalIgnoreCase))
						continue;

					if (withoutTilde.StartsWith("!", StringComparison.Ordinal) ^ !ownedPrerequisites.ContainsKey(withoutTilde.Replace("!", "")))
						return false;
				}

				return true;
			}

			bool IsHidden(Dictionary<string, int> ownedPrerequisites, bool ignoreDisabled)
			{
				// PERF: Avoid LINQ.
				foreach (var prereq in prerequisites)
				{
					if (!prereq.StartsWith("~", StringComparison.Ordinal))
						continue;
					var withoutTilde = prereq.Replace("~", "");
					if (ignoreDisabled && withoutTilde.Equals("disabled", StringComparison.OrdinalIgnoreCase))
						continue;

					if (withoutTilde.StartsWith("!", StringComparison.Ordinal) ^ !ownedPrerequisites.ContainsKey(withoutTilde.Replace("!", "")))
						return true;
				}

				return false;
			}

			public void Update(Dictionary<string, int> ownedPrerequisites, ITechTreeActorFilter[] filters)
			{
				var blockedByFilter = false;
				var ignoreDisabled = false;
				for (var i = 0; i < filters.Length; i++)
				{
					if (filters[i].IsActorBlocked(Key))
					{
						blockedByFilter = true;
						break;
					}

					if (filters[i].IsActorDisabledOverrideUnlocked(Key))
						ignoreDisabled = true;
				}

				var hasReachedLimit = limit > 0 && ownedPrerequisites.TryGetValue(Key, out var count) && count >= limit;

				// The '!' annotation inverts prerequisites: "I'm buildable if this prerequisite *isn't* met"
				var nowHasPrerequisites = !blockedByFilter && !hasReachedLimit && HasPrerequisites(ownedPrerequisites, ignoreDisabled);
				var nowHidden = blockedByFilter || IsHidden(ownedPrerequisites, ignoreDisabled);

				if (initialized == false)
				{
					initialized = true;
					hasPrerequisites = !nowHasPrerequisites;
					hidden = !nowHidden;
				}

				// Hide the item from the UI if a prereq annotated with '~' is not met.
				if (nowHidden && !hidden)
					RegisteredBy.PrerequisitesItemHidden(Key);

				if (!nowHidden && hidden)
					RegisteredBy.PrerequisitesItemVisible(Key);

				if (nowHasPrerequisites && !hasPrerequisites)
					RegisteredBy.PrerequisitesAvailable(Key);

				if (!nowHasPrerequisites && hasPrerequisites)
					RegisteredBy.PrerequisitesUnavailable(Key);

				hidden = nowHidden;
				hasPrerequisites = nowHasPrerequisites;
			}
		}
	}
}
