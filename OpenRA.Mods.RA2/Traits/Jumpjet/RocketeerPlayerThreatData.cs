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
using OpenRA.Mods.Common.FileFormats;
using OpenRA.Mods.Common.Traits;
using OpenRA.Graphics;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public sealed class RocketeerPlayerThreatDataInfo : TraitInfo, IRulesetLoaded
	{
		Dictionary<ActorInfo, (int Strength, int Cost)> profiles;
		internal Dictionary<ActorInfo, int> BuildingCosts { get; private set; }

		public override object Create(ActorInitializer init) { return new RocketeerPlayerThreatData(init.Self, profiles, BuildingCosts); }

		public void RulesetLoaded(Ruleset rules, ActorInfo info)
		{
			using var stream = Game.ModData.DefaultFileSystem.Open("rules.ini");
			var ini = new IniFile(stream);
			var sections = ini.Sections.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
			var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var buildings = new HashSet<string>(sections["BuildingTypes"].Select(e => e.Value), StringComparer.OrdinalIgnoreCase);
			foreach (var list in new[] { "VehicleTypes", "AircraftTypes", "BuildingTypes", "InfantryTypes" })
				foreach (var entry in sections[list]) names.Add(entry.Value);
			profiles = new Dictionary<ActorInfo, (int, int)>();
			BuildingCosts = new Dictionary<ActorInfo, int>();
			foreach (var actor in rules.Actors.Values)
			{
				if (!names.Contains(actor.Name) || !actor.HasTraitInfo<IHealthInfo>()) continue;
				var type = sections[actor.Name];
				var strength = RocketeerTargetRules.GetInt(type, "Strength");
				var cost = RocketeerTargetRules.GetInt(type, "Cost", 0);
				if (buildings.Contains(actor.Name)) BuildingCosts.Add(actor, cost);
				var free = type.GetValue("FreeUnit", null);
				if (buildings.Contains(actor.Name) && !string.IsNullOrEmpty(free)
					&& !string.Equals(free, "none", StringComparison.OrdinalIgnoreCase)
					&& !string.Equals(free, "<none>", StringComparison.OrdinalIgnoreCase))
					cost = Math.Max(0, cost - RocketeerTargetRules.GetInt(sections[free], "Cost", 0));
				profiles.Add(actor, (strength, cost));
			}
		}
	}

	// Only Rocketeer reads this record. No orders or damage modifiers.
	public sealed class RocketeerPlayerThreatData : INotifyDamage, IWorldLoaded, ITick, IGameSaveTraitData, ISync
	{
		readonly Actor playerActor;
		readonly Dictionary<ActorInfo, (int Strength, int Cost)> profiles;
		readonly Func<int, bool> eligible;
		readonly NativeHouseRandom nativeRandom;
		readonly RocketeerHouseData houseData;
		bool houseLoaded;
		NativeThreatRecords records;
		LongBitSet<PlayerBitMask> allies;
		[Sync] int dataHash;
		[Sync] public int RandomStateHash => nativeRandom.StateHash;
		[Sync] public int HouseStateHash => houseData.StateHash(Array.IndexOf(playerActor.World.Players, playerActor.Owner));

		public RocketeerPlayerThreatData(Actor playerActor, Dictionary<ActorInfo, (int Strength, int Cost)> profiles,
			Dictionary<ActorInfo, int> buildingCosts)
		{
			this.playerActor = playerActor;
			this.profiles = profiles;
			eligible = Eligible;
			nativeRandom = NativeHouseRandom.For(playerActor.World);
			houseData = RocketeerHouseData.For(playerActor.World, buildingCosts);
		}

		void IWorldLoaded.WorldLoaded(World world, WorldRenderer renderer)
		{
			houseData.Initialize();
			houseLoaded = true;
		}

		void ITick.Tick(Actor self) { houseData.QueueSimulation(); }

		internal void SimulateHouse(int frame, int index, NativeHouseThreatAI.House[] houses, NativeHouseThreatAI ai)
		{
			AdvanceSimulation();
			records.Advance(frame / 100);
			ai.Tick(frame, index, houses, records, nativeRandom, eligible);
			dataHash = records.StateHash;
		}

		bool Eligible(int index)
		{
			var other = playerActor.World.Players[index];
			return other != playerActor.Owner && other.WinState != WinState.Lost
				&& !allies.Overlaps(other.PlayerMask);
		}

		// Only simulation callbacks advance the ledger; reads and save serialization stay pure.
		internal void AdvanceSimulation()
		{
			if (records == null)
			{
				records = new NativeThreatRecords(playerActor.World.Players.Length);
				allies = playerActor.Owner.AlliedPlayersMask;
			}
			// 100 native 48ms frames; do not decay before actor damage on the exact boundary.
			records.Advance(NativeThreatRecords.DecayEpoch(playerActor.World.WorldTick, playerActor.World.Timestep));
			var current = playerActor.Owner.AlliedPlayersMask;
			if (current == allies) { dataHash = records.StateHash; return; }
			var previous = allies;
			allies = current;
			for (var i = 0; i < records.Count; i++)
			{
				var mask = playerActor.World.Players[i].PlayerMask;
				if (current.Overlaps(mask) && !previous.Overlaps(mask)) records.ClearAlly(i, eligible);
			}
			dataHash = records.StateHash;
		}

		internal Player ReadPreferredEnemy(Rocketeer reader)
		{
			return ReadPreferredEnemy();
		}

		internal Player ReadPreferredEnemy()
		{
			return records == null || records.Preferred < 0 ? null : playerActor.World.Players[records.Preferred];
		}

		// Explicit native MakeEnemy contribution only; callers retain control of host diplomacy.
		public void RecordMakeEnemy(Player other)
		{
			var world = playerActor.World;
			var index = Array.IndexOf(world.Players, other);
			if (other == null || other.World != world || other == playerActor.Owner || index < 0)
				throw new ArgumentException("Rocketeer MakeEnemy requires another player in the same world.", nameof(other));
			if (playerActor.Owner.NonCombatant || other.NonCombatant) return;
			AdvanceSimulation();
			records.Add(index, 1, eligible);
			dataHash = records.StateHash;
		}

		List<MiniYamlNode> IGameSaveTraitData.IssueTraitData(Actor self)
		{
			var snapshot = records?.Capture() ?? (new int[self.World.Players.Length], 0, -1);
			var random = nativeRandom.Capture();
			var cachedAllies = Enumerable.Range(0, self.World.Players.Length)
				.Where(i => allies.Overlaps(self.World.Players[i].PlayerMask)).ToArray();
			var data = new List<MiniYamlNode>
			{
				new MiniYamlNode("WorldTick", FieldSaver.FormatValue(self.World.WorldTick)),
				new MiniYamlNode("HasRecords", FieldSaver.FormatValue(records != null)),
				new MiniYamlNode("Players", FieldSaver.FormatValue(self.World.Players.Select(p => p.InternalName).ToArray())),
				new MiniYamlNode("Amounts", FieldSaver.FormatValue(snapshot.Amounts)),
				new MiniYamlNode("DecayEpoch", FieldSaver.FormatValue(snapshot.Epoch)),
				new MiniYamlNode("Preferred", FieldSaver.FormatValue(snapshot.Preferred)),
				new MiniYamlNode("CachedAllies", FieldSaver.FormatValue(cachedAllies)),
				new MiniYamlNode("RandomWords", FieldSaver.FormatValue(random.Words)),
				new MiniYamlNode("RandomFirst", FieldSaver.FormatValue(random.First)),
				new MiniYamlNode("RandomSecond", FieldSaver.FormatValue(random.Second)),
			};
			if (houseLoaded)
			{
				var house = houseData.Capture(Array.IndexOf(self.World.Players, self.Owner));
				data.Add(new MiniYamlNode("HouseCenter", FieldSaver.FormatValue(new[] { house.Center.X, house.Center.Y, house.Center.Z })));
				data.Add(new MiniYamlNode("HouseNextPoll", FieldSaver.FormatValue(house.NextPoll)));
				data.Add(new MiniYamlNode("HouseFrame", FieldSaver.FormatValue(house.Frame)));
			}
			return data;
		}

		void IGameSaveTraitData.ResolveTraitData(Actor self, List<MiniYamlNode> data)
		{
			if (self.World.IsReplay) return;
			var nodes = data.ToDictionary(n => n.Key, n => n.Value.Value);
			// Saves replay simulation orders first; an older UI snapshot must not roll that state back.
			if (FieldLoader.GetValue<int>("WorldTick", nodes["WorldTick"]) != self.World.WorldTick) return;
			var players = self.World.Players;
			var names = FieldLoader.GetValue<string[]>("Players", nodes["Players"]);
			var cachedAllies = FieldLoader.GetValue<int[]>("CachedAllies", nodes["CachedAllies"]);
			if (!names.SequenceEqual(players.Select(p => p.InternalName))
				|| cachedAllies.Any(i => i < 0 || i >= players.Length))
				throw new InvalidOperationException("Native threat record players do not match the saved game.");
			records = FieldLoader.GetValue<bool>("HasRecords", nodes["HasRecords"]) ? new NativeThreatRecords(players.Length) : null;
			records?.Restore(FieldLoader.GetValue<int[]>("Amounts", nodes["Amounts"]),
				FieldLoader.GetValue<int>("DecayEpoch", nodes["DecayEpoch"]),
				FieldLoader.GetValue<int>("Preferred", nodes["Preferred"]));
			nativeRandom.Restore(FieldLoader.GetValue<uint[]>("RandomWords", nodes["RandomWords"]),
				FieldLoader.GetValue<int>("RandomFirst", nodes["RandomFirst"]),
				FieldLoader.GetValue<int>("RandomSecond", nodes["RandomSecond"]));
			allies = default;
			foreach (var i in cachedAllies) allies = allies.Union(players[i].PlayerMask);
			if (houseLoaded && nodes.TryGetValue("HouseCenter", out var centerText))
			{
				var center = FieldLoader.GetValue<int[]>("HouseCenter", centerText);
				if (center.Length != 3) throw new InvalidOperationException("Invalid native House center snapshot.");
				houseData.Restore(Array.IndexOf(players, self.Owner), new JumpjetPosition(center[0], center[1], center[2]),
					FieldLoader.GetValue<int>("HouseNextPoll", nodes["HouseNextPoll"]),
					FieldLoader.GetValue<int>("HouseFrame", nodes["HouseFrame"]));
			}
			dataHash = records?.StateHash ?? 0;
		}

		void INotifyDamage.Damaged(Actor victim, AttackInfo e)
		{
			houseData.Damaged(victim);
			if (e.Attacker == null || !profiles.TryGetValue(victim.Info, out var profile)) return;
			var damage = e.Damage.Value > 0 ? Math.Min(e.PreviousHP, e.Damage.Value) : e.Damage.Value;
			AdvanceSimulation();
			var index = Array.IndexOf(victim.World.Players, e.Attacker.Owner);
			if (index < 0) return;
			var weight = NativeThreatRecords.Weight(damage, profile.Strength, profile.Cost);
			records.Add(index, weight, eligible);
			dataHash = records.StateHash;
		}

	}
}
