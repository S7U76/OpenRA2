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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Yuri's Revenge deployed Slave Miner: spawns/regenerates mining slaves, accepts harvested ore cash, and frees slaves when destroyed.")]
	public class YrSlaveMinerInfo : PausableConditionalTraitInfo
	{
		[ActorReference]
		[Desc("Slave actor type spawned by this miner.")]
		public readonly string SlaveActor = "slav";

		[Desc("Maximum number of slaves maintained by this miner.")]
		public readonly int SlaveCount = 5;

		[Desc("Ticks required to regenerate a lost slave.")]
		public readonly int RespawnTicks = 300;

		[Desc("Radius (in cells) around the miner to spawn slaves.")]
		public readonly int SpawnRadius = 2;

		[Desc("Free living slaves to the attacker's side when the Slave Miner is destroyed.")]
		public readonly bool FreeSlavesOnDeath = true;

		[Desc("Fallback player name if the killer is neutral or the owner themselves.")]
		public readonly string FallbackFreeOwner = "Neutral";

		[Desc("Sounds played when a slave deposits ore.")]
		public readonly string[] DepositSounds = Array.Empty<string>();

		[Desc("Automatically undeploy and relocate to the nearest explored ore field when no ore is within HarvestSearchRadius.")]
		public readonly bool AutoRelocate = true;

		[Desc("Radius (in cells) around the deployed miner considered local for harvesting before relocating.")]
		public readonly int HarvestSearchRadius = 12;

		[Desc("Ticks all slaves must remain idle with no nearby ore before the miner automatically packs up to relocate.")]
		public readonly int RelocateIdleTicks = 45;

		public override object Create(ActorInitializer init) => new YrSlaveMiner(this);
	}

	public class YrSlaveMiner : PausableConditionalTrait<YrSlaveMinerInfo>, ITick, INotifyKilled, INotifyOwnerChanged, INotifyTransform, INotifyActorDisposing, ISync
	{
		readonly List<Actor> slaves = new();

		[Sync]
		int respawnTimer;

		[Sync]
		int relocateIdleTicks;

		[Sync]
		bool relocating;

		CPos? pendingRelocateTarget;
		bool initialized;

		public IReadOnlyList<Actor> Slaves => slaves;

		public YrSlaveMiner(YrSlaveMinerInfo info)
			: base(info) { }

		internal static Player ResolveLiberator(Player minerOwner, Player attackerOwner, World world, string fallbackName)
		{
			if (attackerOwner != null && attackerOwner != minerOwner && !attackerOwner.NonCombatant)
				return attackerOwner;

			return world.Players.FirstOrDefault(p => p.InternalName == fallbackName) ?? minerOwner;
		}

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled || IsTraitPaused || !self.IsInWorld)
				return;

			slaves.RemoveAll(s => s == null || s.IsDead || s.Disposed);

			if (!initialized)
			{
				initialized = true;
				for (var i = 0; i < Info.SlaveCount; i++)
					SpawnSlave(self);
				return;
			}

			if (slaves.Count >= Info.SlaveCount)
			{
				respawnTimer = 0;
			}
			else if (++respawnTimer >= Info.RespawnTicks)
			{
				respawnTimer = 0;
				SpawnSlave(self);
			}

			TickAutoRelocate(self);
		}

		void TickAutoRelocate(Actor self)
		{
			if (!Info.AutoRelocate || relocating || !self.IsIdle)
				return;

			if (slaves.Count == 0)
			{
				relocateIdleTicks = 0;
				return;
			}

			foreach (var slave in slaves)
			{
				var harvester = slave.TraitOrDefault<YrSlaveHarvester>();
				if (harvester != null && !harvester.IsIdleAndEmpty)
				{
					relocateIdleTicks = 0;
					return;
				}
			}

			if (++relocateIdleTicks < Info.RelocateIdleTicks)
				return;

			relocateIdleTicks = 0;

			var resources = self.World.WorldActor.TraitOrDefault<IResourceLayer>();
			if (resources == null || HasNearbyOre(self.World, resources, self.Location, Info.HarvestSearchRadius))
				return;

			var distantOre = FindNearestExploredOre(self.World, self.Owner, resources, self.Location);
			if (distantOre == null)
				return;

			var transforms = self.TraitOrDefault<Transforms>();
			if (transforms == null || !transforms.CanDeploy())
				return;

			pendingRelocateTarget = distantOre.Value;
			relocating = true;
			transforms.DeployTransform(false);
		}

		internal static bool HasNearbyOre(World world, IResourceLayer resources, CPos center, int radius)
		{
			foreach (var cell in world.Map.FindTilesInCircle(center, radius))
			{
				if (world.Map.Contains(cell) && resources.GetResource(cell).Type != null)
					return true;
			}

			return false;
		}

		internal static CPos? FindNearestExploredOre(World world, Player owner, IResourceLayer resources, CPos origin)
		{
			CPos? best = null;
			var bestDist = int.MaxValue;
			foreach (var cell in world.Map.AllCells)
			{
				if (resources.GetResource(cell).Type == null)
					continue;

				if (!owner.Shroud.IsExplored(cell))
					continue;

				var dist = (cell - origin).LengthSquared;
				if (dist < bestDist
					|| (dist == bestDist && best.HasValue && (cell.Y < best.Value.Y || (cell.Y == best.Value.Y && cell.X < best.Value.X))))
				{
					bestDist = dist;
					best = cell;
				}
			}

			return best;
		}

		void SpawnSlave(Actor self)
		{
			var spawnCell = FindSpawnCell(self);
			self.World.AddFrameEndTask(w =>
			{
				if (self.IsDead || self.Disposed || !self.IsInWorld || slaves.Count >= Info.SlaveCount)
					return;

				var td = new TypeDictionary
				{
					new OwnerInit(self.Owner),
					new LocationInit(spawnCell),
					new FacingInit(WAngle.FromFacing(w.SharedRandom.Next(256)))
				};

				var slave = w.CreateActor(Info.SlaveActor.ToLowerInvariant(), td);
				slaves.Add(slave);
				slave.TraitOrDefault<YrSlaveHarvester>()?.BindMaster(slave, self);
			});
		}

		CPos FindSpawnCell(Actor self)
		{
			var origin = self.Location;
			var candidates = self.World.Map.FindTilesInAnnulus(origin, 1, Math.Max(1, Info.SpawnRadius))
				.Where(c => self.World.Map.Contains(c))
				.ToList();

			return candidates.Count > 0 ? candidates.Random(self.World.SharedRandom) : origin;
		}

		public void AcceptResources(Actor self, int cashValue)
		{
			if (cashValue <= 0 || self.IsDead || self.Disposed)
				return;

			self.Owner.PlayerActor.Trait<PlayerResources>().GiveCash(cashValue);
			foreach (var notify in self.World.ActorsWithTrait<INotifyResourceAccepted>())
			{
				if (notify.Actor.Owner != self.Owner)
					continue;

				notify.Trait.OnResourceAccepted(notify.Actor, self, "Ore", 1, cashValue);
			}

			if (self.Owner.IsAlliedWith(self.World.RenderPlayer))
				self.World.AddFrameEndTask(w => w.Add(new FloatingText(self.CenterPosition + new WVec(0, 0, 1024), self.Owner.Color, cashValue, 30)));
			Game.Sound.PlayNotification(self.World.Map.Rules, self.Owner, "Sounds", "CashTickUp", self.Owner.Faction.InternalName);
			if (Info.DepositSounds.Length > 0)
				Game.Sound.Play(SoundType.World, Info.DepositSounds, self.World, self.CenterPosition);
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			if (!Info.FreeSlavesOnDeath)
			{
				DisposeSlaves(self);
				return;
			}

			var liberator = ResolveLiberator(self.Owner, e.Attacker?.Owner, self.World, Info.FallbackFreeOwner);
			var alive = slaves.Where(s => s != null && !s.IsDead && !s.Disposed).ToArray();
			slaves.Clear();

			self.World.AddFrameEndTask(_ =>
			{
				foreach (var slave in alive)
				{
					if (slave.IsDead || slave.Disposed)
						continue;

					slave.TraitOrDefault<YrSlaveHarvester>()?.Liberate(slave, liberator);
				}
			});
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			var alive = slaves.Where(s => s != null && !s.IsDead && !s.Disposed).ToArray();
			self.World.AddFrameEndTask(_ =>
			{
				foreach (var slave in alive)
				{
					if (!slave.IsDead && !slave.Disposed)
						slave.ChangeOwner(newOwner);
				}
			});
		}

		void INotifyTransform.BeforeTransform(Actor self)
		{
			// Pack living slaves back inside the mobile Slave Miner.
			DisposeSlaves(self);
		}

		void INotifyTransform.OnTransform(Actor self) { }

		void INotifyTransform.AfterTransform(Actor toActor)
		{
			if (!pendingRelocateTarget.HasValue)
				return;

			var target = pendingRelocateTarget.Value;
			pendingRelocateTarget = null;
			toActor.TraitOrDefault<YrSlaveMinerMobile>()?.BeginRelocate(toActor, target);
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			DisposeSlaves(self);
		}

		void DisposeSlaves(Actor self)
		{
			var alive = slaves.Where(s => s != null && !s.Disposed).ToArray();
			slaves.Clear();
			if (alive.Length == 0)
				return;

			self.World.AddFrameEndTask(_ =>
			{
				foreach (var slave in alive)
					if (!slave.Disposed)
						slave.Dispose();
			});
		}
	}

	[Desc("Yuri's Revenge Slave harvester unit: mines nearby ore/gems for its YrSlaveMiner master and becomes free infantry if liberated.")]
	public class YrSlaveHarvesterInfo : TraitInfo, Requires<IMoveInfo>
	{
		[Desc("Search radius (in cells) around the master Slave Miner for ore/gems.")]
		public readonly int SearchRadius = 12;

		[Desc("Ticks spent mining a load on a resource cell.")]
		public readonly int MineTicks = 75;

		[Desc("Number of resource bales harvested per trip.")]
		public readonly int HarvestBales = 2;

		[Desc("Condition granted when the slave is liberated from its Slave Miner.")]
		[GrantedConditionReference]
		public readonly string LiberatedCondition = "liberated";

		public override object Create(ActorInitializer init) => new YrSlaveHarvester(this);
	}

	public class YrSlaveHarvester : ITick, ISync
	{
		const int StateIdle = 0;
		const int StateMovingToOre = 1;
		const int StateMining = 2;
		const int StateReturningToMaster = 3;
		const int StateLiberated = 4;

		readonly YrSlaveHarvesterInfo info;
		Actor master;
		CPos? targetOreCell;

		[Sync]
		int state = StateIdle;

		[Sync]
		int mineProgress;

		[Sync]
		int carriedCash;

		public bool IsLiberated => state == StateLiberated;
		internal bool IsIdleAndEmpty => state == StateIdle && carriedCash == 0;

		public YrSlaveHarvester(YrSlaveHarvesterInfo info)
		{
			this.info = info;
		}

		public void BindMaster(Actor self, Actor masterActor)
		{
			master = masterActor;
			state = StateIdle;
			mineProgress = 0;
			carriedCash = 0;
		}

		public void Liberate(Actor self, Player newOwner)
		{
			master = null;
			targetOreCell = null;
			carriedCash = 0;
			mineProgress = 0;
			state = StateLiberated;
			self.CancelActivity();

			if (newOwner != null && self.Owner != newOwner)
				self.ChangeOwner(newOwner);

			if (!string.IsNullOrEmpty(info.LiberatedCondition))
				self.GrantCondition(info.LiberatedCondition);
		}

		void ITick.Tick(Actor self)
		{
			if (state == StateLiberated || !self.IsInWorld || self.IsDead)
				return;

			if (master == null || master.IsDead || master.Disposed || !master.IsInWorld)
				return;

			var move = self.Trait<IMove>();
			var resources = self.World.WorldActor.TraitOrDefault<IResourceLayer>();

			switch (state)
			{
				case StateIdle:
				{
					if (resources == null)
						return;

					targetOreCell = FindNearestOre(self, resources);
					if (targetOreCell == null)
						return;

					state = StateMovingToOre;
					self.QueueActivity(false, move.MoveTo(targetOreCell.Value, 1));
					break;
				}

				case StateMovingToOre:
				{
					if (!self.IsIdle)
						return;

					if (targetOreCell == null || resources == null || resources.GetResource(targetOreCell.Value).Type == null)
					{
						state = StateIdle;
						return;
					}

					if ((self.Location - targetOreCell.Value).LengthSquared <= 2)
					{
						mineProgress = 0;
						state = StateMining;
					}
					else
					{
						state = StateIdle;
					}

					break;
				}

				case StateMining:
				{
					if (targetOreCell == null || resources == null)
					{
						state = StateIdle;
						return;
					}

					if (++mineProgress < info.MineTicks)
						return;

					var playerRes = self.Owner.PlayerActor.Trait<PlayerResources>();
					carriedCash = 0;
					for (var i = 0; i < info.HarvestBales; i++)
					{
						var resType = resources.GetResource(targetOreCell.Value).Type;
						if (resType == null)
							break;

						var removed = resources.RemoveResource(resType, targetOreCell.Value, 1);
						if (removed == 0)
							break;

						carriedCash += playerRes.Info.ResourceValues.TryGetValue(resType, out var val) ? val * removed : 25 * removed;
					}

					if (carriedCash <= 0)
					{
						state = StateIdle;
						return;
					}

					state = StateReturningToMaster;
					self.QueueActivity(false, move.MoveWithinRange(Target.FromActor(master), WDist.FromCells(1)));
					break;
				}

				case StateReturningToMaster:
				{
					if (!self.IsIdle)
						return;

					var masterTarget = Target.FromActor(master);
					if (masterTarget.IsInRange(self.CenterPosition, WDist.FromCells(2))
						|| (self.CenterPosition - master.CenterPosition).HorizontalLength <= WDist.FromCells(4).Length)
					{
						master.TraitOrDefault<YrSlaveMiner>()?.AcceptResources(master, carriedCash);
						carriedCash = 0;
						state = StateIdle;
					}
					else
					{
						self.QueueActivity(false, move.MoveWithinRange(masterTarget, WDist.FromCells(1)));
					}

					break;
				}
			}
		}

		CPos? FindNearestOre(Actor self, IResourceLayer resources)
		{
			var center = master.Location;
			CPos? best = null;
			var bestDist = int.MaxValue;
			foreach (var cell in self.World.Map.FindTilesInCircle(center, info.SearchRadius))
			{
				if (!self.World.Map.Contains(cell) || resources.GetResource(cell).Type == null)
					continue;

				var dist = (cell - center).LengthSquared;
				if (dist < bestDist)
				{
					bestDist = dist;
					best = cell;
				}
			}

			return best;
		}
	}

	[Desc("Handles automatic relocation and redeployment for the mobile Yuri's Revenge Slave Miner vehicle.")]
	public class YrSlaveMinerMobileInfo : TraitInfo, Requires<IMoveInfo>, Requires<TransformsInfo>
	{
		[Desc("Maximum search radius (in cells) around the target ore patch to find a valid deploy site.")]
		public readonly int DeploySearchRadius = 8;

		[Desc("Maximum number of re-routing attempts if the chosen deploy cell becomes blocked.")]
		public readonly int MaxRelocateRetries = 3;

		public override object Create(ActorInitializer init) => new YrSlaveMinerMobile(this);
	}

	public class YrSlaveMinerMobile : ITick, IResolveOrder, ISync
	{
		readonly YrSlaveMinerMobileInfo info;

		[Sync]
		bool relocating;

		[Sync]
		int retryCount;

		CPos targetOreCell;
		CPos? deployCell;

		public bool IsRelocating => relocating;

		public YrSlaveMinerMobile(YrSlaveMinerMobileInfo info)
		{
			this.info = info;
		}

		public void BeginRelocate(Actor self, CPos oreCell)
		{
			relocating = true;
			retryCount = 0;
			targetOreCell = oreCell;
			deployCell = null;
			TryMoveToDeployCell(self);
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			// Any manual player command immediately overrides automatic relocation.
			if (relocating)
			{
				relocating = false;
				deployCell = null;
			}
		}

		void ITick.Tick(Actor self)
		{
			if (!relocating || !self.IsInWorld || self.IsDead)
				return;

			if (!self.IsIdle)
				return;

			var transforms = self.Trait<Transforms>();
			if (deployCell.HasValue && self.Location == deployCell.Value && transforms.CanDeploy())
			{
				relocating = false;
				deployCell = null;
				transforms.DeployTransform(false);
				return;
			}

			var resources = self.World.WorldActor.TraitOrDefault<IResourceLayer>();
			if (resources != null && YrSlaveMiner.HasNearbyOre(self.World, resources, self.Location, 12) && transforms.CanDeploy())
			{
				relocating = false;
				deployCell = null;
				transforms.DeployTransform(false);
				return;
			}

			if (++retryCount > info.MaxRelocateRetries)
			{
				relocating = false;
				deployCell = null;
				return;
			}

			if (resources != null)
			{
				var refreshedOre = YrSlaveMiner.FindNearestExploredOre(self.World, self.Owner, resources, self.Location);
				if (refreshedOre.HasValue)
					targetOreCell = refreshedOre.Value;
			}

			TryMoveToDeployCell(self);
		}

		void TryMoveToDeployCell(Actor self)
		{
			var transforms = self.Trait<Transforms>();
			var candidate = FindDeployCellNearOre(self, targetOreCell, transforms);
			if (!candidate.HasValue)
			{
				relocating = false;
				deployCell = null;
				return;
			}

			deployCell = candidate.Value;
			if (self.Location == deployCell.Value)
				return;

			var move = self.Trait<IMove>();
			self.QueueActivity(false, move.MoveTo(deployCell.Value, 0));
		}

		CPos? FindDeployCellNearOre(Actor self, CPos oreCell, Transforms transforms)
		{
			var world = self.World;
			if (!world.Map.Rules.Actors.TryGetValue(transforms.Info.IntoActor, out var intoInfo))
				return null;

			var buildingInfo = intoInfo.TraitInfoOrDefault<BuildingInfo>();
			var mobile = self.TraitOrDefault<Mobile>();
			var resources = world.WorldActor.TraitOrDefault<IResourceLayer>();
			CPos? best = null;
			var bestScore = int.MaxValue;

			foreach (var cell in world.Map.FindTilesInCircle(oreCell, info.DeploySearchRadius))
			{
				if (!world.Map.Contains(cell))
					continue;

				if (mobile != null && !mobile.CanEnterCell(cell))
					continue;

				if (buildingInfo != null && !world.CanPlaceBuilding(cell + transforms.Info.Offset, intoInfo, buildingInfo, self))
					continue;

				// Prefer clear ground right next to the ore field rather than on top of ore tiles.
				var onOrePenalty = resources != null && resources.GetResource(cell).Type != null ? 16 : 0;
				var oreDistSq = (cell - oreCell).LengthSquared;
				var selfDistSq = (cell - self.Location).LengthSquared;
				var score = oreDistSq * 4 + onOrePenalty + selfDistSq / 16;

				if (score < bestScore
					|| (score == bestScore && best.HasValue && (cell.Y < best.Value.Y || (cell.Y == best.Value.Y && cell.X < best.Value.X))))
				{
					bestScore = score;
					best = cell;
				}
			}

			return best;
		}
	}
}
