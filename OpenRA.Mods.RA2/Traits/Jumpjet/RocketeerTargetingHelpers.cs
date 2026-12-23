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
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	// Invisible3 (Arcing=no, SubjectToElevation=no), Rocketeer (not a CellClass).
	internal static class RocketeerWeaponRange
	{
		internal static bool Contains(Actor self, in Target target, WDist range, WDist minimum = default)
		{
			if (target.Type == TargetType.Invalid) return false;
			var targetMotion = target.Type == TargetType.Actor ? target.Actor.TraitOrDefault<Rocketeer>() : null;
			var point = targetMotion?.HostPosition ?? Rocketeer.FromWorld(target.CenterPosition);
			var info = target.Type == TargetType.Actor ? target.Actor.Info
				: target.Type == TargetType.FrozenActor ? target.FrozenActor.Info : null;
			var dimensions = info?.TraitInfoOrDefault<BuildingInfo>()?.Dimensions ?? default;
			var movement = self.Trait<Rocketeer>();
			var from = movement.HostPosition;
			var cell = movement.TopLeft;
			var bridgeZ = (JumpjetBridgeMap.For(self.World).Flags(cell) & 0x100) != 0
				? ((IJumpjetWorld)movement).FloorHeight(movement.Motion.Position) + 416 : (int?)null;
			return Contains(from, point, range.Length / 4,
				(dimensions.X + dimensions.Y) * 64, minimum.Length / 4, bridgeZ);
		}

		internal static bool Contains(JumpjetPosition from, JumpjetPosition target, int range, int buildingRadius = 0, int minimum = 0, int? bridgeZ = null)
		{
			if (range == -512) return true;
			var x = (double)(from.X - target.X);
			var y = (double)(from.Y - target.Y);
			var z = (double)(from.Z - target.Z);
			var squared = x * x + y * y + z * z;
			var single = (float)squared;
			if (single > squared) single = MathF.BitDecrement(single);
			var distance = (int)JumpjetMath.Sqrt(single);
			return distance >= minimum && distance <= unchecked(range + buildingRadius)
				&& (!bridgeZ.HasValue || from.Z >= bridgeZ.Value || target.Z < bridgeZ.Value);
		}
	}

	// Private Rocketeer reader: no changes to spy appearance, building traits or other units' targeting.
	internal sealed class RocketeerDisguiseDetection
	{
		static readonly ConditionalWeakTable<World, RocketeerDisguiseDetection> Worlds = new();
		readonly Dictionary<ActorInfo, (int Range, bool Powered)> profiles;
		readonly Dictionary<ActorInfo, RocketeerNativeTargetsInfo.Profile> types;
		readonly HashSet<Actor> detectors = new();
		readonly HashSet<Actor> powerBuildings = new();

		internal static RocketeerDisguiseDetection For(World world, Dictionary<ActorInfo, (int Range, bool Powered)> profiles,
			Dictionary<ActorInfo, RocketeerNativeTargetsInfo.Profile> types)
		{
			return Worlds.GetValue(world, w => new RocketeerDisguiseDetection(w, profiles, types));
		}

		RocketeerDisguiseDetection(World world, Dictionary<ActorInfo, (int Range, bool Powered)> profiles,
			Dictionary<ActorInfo, RocketeerNativeTargetsInfo.Profile> types)
		{
			this.profiles = profiles;
			this.types = types;
			world.ActorAdded += Add;
			world.ActorRemoved += Remove;
			foreach (var actor in world.Actors) Add(actor);
		}

		void Add(Actor actor)
		{
			if (profiles.ContainsKey(actor.Info)) detectors.Add(actor);
			if (types.TryGetValue(actor.Info, out var type) && type.Power != 0) powerBuildings.Add(actor);
		}

		void Remove(Actor actor) { detectors.Remove(actor); powerBuildings.Remove(actor); }

		internal bool HasPower(Player observer)
		{
			var generated = 0;
			var used = 0;
			foreach (var actor in powerBuildings)
			{
				if (actor.Owner != observer || actor.IsDead || !actor.IsInWorld) continue;
				var type = types[actor.Info];

				// Use the same directed division/multiplication as House threat weights.
				if (type.Power > 0) generated = unchecked(generated + NativeThreatRecords.Weight(actor.Trait<IHealth>().HP, type.Strength, type.Power));
				else used = unchecked(used - type.Power);
			}

			// The existing sabotage event supplies its active state; host power amounts are never read.
			if (observer.PlayerActor.Trait<PowerManager>().PowerOutageRemainingTicks > 0) generated = 0;
			return Math.Max(0, generated) >= Math.Max(0, used);
		}

		// Building uses strict squared cell distance; reads a signed short.
		internal static bool Covers(int x, int y, int radius) => x * x + y * y < radius * radius;
		internal static bool Concealed(bool disguised, bool ownerAllied, int counter, bool apparentAllied)
			=> disguised && !ownerAllied && counter <= 0 && apparentAllied;

		internal int Counter(Actor target, Player observer)
		{
			var position = Rocketeer.FromWorld(target.CenterPosition);
			var hasPower = HasPower(observer);
			short counter = 0;
			foreach (var actor in detectors)
			{
				if (actor.Owner != observer || actor.IsDead || !actor.IsInWorld
					|| actor.IsConditionActive("build-incomplete") || actor.IsConditionActive("chronodisable")) continue;
				var profile = profiles[actor.Info];
				if (profile.Powered && !hasPower) continue;
				var center = Rocketeer.FromWorld(actor.CenterPosition);
				if (Covers(position.X / 256 - center.X / 256, position.Y / 256 - center.Y / 256, profile.Range))
					counter = unchecked((short)(counter + 1));
			}

			return counter;
		}

		internal bool IsConcealed(Actor target, Player observer)
		{
			var disguise = target.EffectiveOwner;
			if (disguise?.Disguised != true) return false;
			var apparent = disguise.Owner;
			return Concealed(true, target.Owner.IsAlliedWith(observer), Counter(target, observer),
				apparent == null || apparent == observer || observer.IsAlliedWith(apparent));
		}
	}
}
