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
using OpenRA.Effects;
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.AresPhobos
{
	public enum AresSuperweaponType
	{
		GenericWarhead,
		UnitDelivery,
		DropPod,
		Protect,
		Reveal,
		SpyPlane,
		ChronoSphere,
		LightningStorm,
		Nuke,
		GeneticMutator,
		PsychicDominator,
		Battery
	}

	public enum AresAITargetingMode
	{
		None,
		Offensive,
		Stealth,
		Base,
		Self,
		ParaDrop,
		IronCurtain,
		ForceShield,
		GeneticMutator,
		PsychicDominator
	}

	[Desc("Native C# port of Ares custom SuperWeaponTypes (SW.*): UnitDelivery, DropPod, GenericWarhead, Protect, Reveal, SpyPlane, ChronoSphere, LightningStorm, Nuke, GeneticMutator, and PsychicDominator.")]
	public class AresSuperweaponPowerInfo : SupportPowerInfo
	{
		[Desc("Ares SW.Type behavior mode.")]
		public readonly AresSuperweaponType SWType = AresSuperweaponType.GenericWarhead;

		[Desc("Unit actor IDs delivered by UnitDelivery / DropPod / SpyPlane (SW.DeliverTypes / Deliver.Types).")]
		public readonly string[] DeliverTypes = Array.Empty<string>();

		[Desc("Optional per-country or per-side override for DeliverTypes (ParaDrop.<Country>.Types / [General] *ParaDropInf).")]
		public readonly Dictionary<string, string[]> FactionDeliverTypes = new();

		[Desc("Actor IDs overpowered by Battery superweapons (Battery.Overpower).")]
		public readonly string[] OverpowerActors = Array.Empty<string>();

		[Desc("Whether PsychicDominator captures enemy mobile units (Dominator.Capture).")]
		public readonly bool Capture = true;

		[Desc("Player relationships affected by this superweapon (SW.AffectsHouse).")]
		public readonly PlayerRelationship AffectsHouse = PlayerRelationship.Ally | PlayerRelationship.Neutral | PlayerRelationship.Enemy;

		[Desc("Target types affected by this superweapon (SW.AffectsTarget). Empty = all targets.")]
		public readonly BitSet<TargetableType> AffectsTarget = default;

		[Desc("Effect radius in world units (SW.Range).")]
		public readonly WDist Range = WDist.FromCells(3);

		[Desc("Direct damage applied by GenericWarhead / LightningStorm / Nuke (SW.Damage).")]
		public readonly int Damage = 0;

		[WeaponReference]
		[Desc("Weapon / Warhead definition triggered at impact (SW.Warhead / WeaponType).")]
		public readonly string Weapon = null;

		[Desc("Optional visual animation image played at target (SW.Animation).")]
		public readonly string Animation = null;

		[Desc("Sequence name for SW.Animation.")]
		public readonly string AnimationSequence = "idle";

		[PaletteReference]
		public readonly string AnimationPalette = "effect";

		[Desc("Optional secondary visual animation image played at impact (e.g. Nuke PreImpactAnim / AnimList).")]
		public readonly string SecondaryAnimation = null;

		[PaletteReference]
		public readonly string SecondaryAnimationPalette = "effect";

		[Desc("Altitude in RA2 leptons for SW.Animation (SW.AnimationHeight) so effects render above terrain/buildings without clipping.")]
		public readonly int AnimationHeight = 0;

		[Desc("Duration in ticks for Protect / Reveal / LightningStorm effects.")]
		public readonly int Duration = 250;

		[Desc("Condition granted by Protect mode (defaults to 'invulnerability').")]
		public readonly string ProtectCondition = "invulnerability";

		[Desc("Optional base power outage ticks triggered on activation (e.g. Force Shield style).")]
		public readonly int PowerOutageDuration = 0;

		[Desc("Money delta on activation (Money.Amount / SW.Cost: negative deducts credits, positive grants credits).")]
		public readonly int MoneyAmount = 0;

		[Desc("Actor ID spawned by GeneticMutator when mutating infantry.")]
		public readonly string MutateActor = "brute";

		[Desc("AI targeting hint (SW.AITargeting).")]
		public readonly AresAITargetingMode AITargeting = AresAITargetingMode.Offensive;

		[Desc("If true, enemy AresInhibitor structures within InhibitorRange block activation at that target cell.")]
		public readonly bool RespectInhibitor = true;

		[Desc("Optional sound files (.wav) played at the target location upon superweapon impact.")]
		public readonly string[] ImpactSounds = Array.Empty<string>();

		[Desc("Delay in ticks before Nuke / DropPod / Storm payload impacts.")]
		public readonly int ImpactDelay = 0;

		[Desc("Ares SW.AuxBuildings: player must own at least one of these buildings (or all if AuxBuildingsRequireAll) to enable this superweapon.")]
		public readonly string[] AuxBuildings = Array.Empty<string>();

		[Desc("If true, all AuxBuildings must be owned instead of any single one.")]
		public readonly bool AuxBuildingsRequireAll = false;

		[Desc("Ares SW.NegBuildings: owning any of these buildings disables this superweapon.")]
		public readonly string[] NegBuildings = Array.Empty<string>();

		[Desc("Ares SW.AuxPower: required excess power (positive: ExcessPower >= AuxPower; negative: ExcessPower <= -AuxPower). 0 disables check.")]
		public readonly int AuxPower = 0;

		[Desc("Ares EMPulse.TargetSelf=yes: activates centered on the owning structure itself.")]
		public readonly bool TargetSelf = false;

		[Desc("Ares HunterSeeker: spawns delivered unit near the owning structure and sends it to hunt the nearest enemy.")]
		public readonly bool DeliverAtOwner = false;

		[Desc("Missile image used when launching SWType=Nuke via Ra2NukeLaunch (if sequences exist).")]
		public readonly string NukeMissileImage = "nukemsl";

		public override object Create(ActorInitializer init) => new AresSuperweaponPower(init.Self, this);
	}

	public class AresSuperweaponPower : SupportPower
	{
		public new readonly AresSuperweaponPowerInfo Info;

		public AresSuperweaponPower(Actor self, AresSuperweaponPowerInfo info)
			: base(self, info)
		{
			Info = info;
		}

		public override SupportPowerInstance CreateInstance(string key, SupportPowerManager manager)
		{
			return new AresSupportPowerInstance(key, Info, manager);
		}

		public bool AreAuxConditionsMet(Player owner)
		{
			if (owner == null)
				return false;

			var world = owner.World;
			if (Info.AuxBuildings.Length > 0)
			{
				if (Info.AuxBuildingsRequireAll)
				{
					foreach (var req in Info.AuxBuildings)
					{
						var has = world.Actors.Any(a => a.Owner == owner && a.IsInWorld && !a.IsDead
							&& a.Info.Name.Equals(req, StringComparison.OrdinalIgnoreCase));
						if (!has)
							return false;
					}
				}
				else
				{
					var hasAny = false;
					foreach (var req in Info.AuxBuildings)
					{
						if (world.Actors.Any(a => a.Owner == owner && a.IsInWorld && !a.IsDead
							&& a.Info.Name.Equals(req, StringComparison.OrdinalIgnoreCase)))
						{
							hasAny = true;
							break;
						}
					}

					if (!hasAny)
						return false;
				}
			}

			if (Info.NegBuildings.Length > 0)
			{
				foreach (var neg in Info.NegBuildings)
				{
					if (world.Actors.Any(a => a.Owner == owner && a.IsInWorld && !a.IsDead
						&& a.Info.Name.Equals(neg, StringComparison.OrdinalIgnoreCase)))
						return false;
				}
			}

			if (Info.AuxPower != 0)
			{
				var pm = owner.PlayerActor.TraitOrDefault<PowerManager>();
				if (pm != null)
				{
					if (Info.AuxPower > 0 && pm.ExcessPower < Info.AuxPower)
						return false;
					if (Info.AuxPower < 0 && pm.ExcessPower > -Info.AuxPower)
						return false;
				}
			}

			return true;
		}

		public bool CanAfford(Player owner)
		{
			if (Info.MoneyAmount >= 0 || owner == null)
				return true;

			var resources = owner.PlayerActor.TraitOrDefault<PlayerResources>();
			return resources == null || resources.Cash + resources.Resources >= -Info.MoneyAmount;
		}

		public bool IsTargetInhibited(World world, Player activator, WPos targetPos)
		{
			if (!Info.RespectInhibitor)
				return false;

			return AresInhibitor.IsInhibitedFor(world, activator, targetPos);
		}

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			if (Info.TargetSelf)
			{
				self.World.IssueOrder(new Order(order, manager.Self, Target.FromCell(self.World, self.Location), false)
				{
					SuppressVisualFeedback = true
				});
				return;
			}

			if (Info.SWType == AresSuperweaponType.ChronoSphere)
			{
				self.World.OrderGenerator = new SelectAresChronoSourceTarget(order, manager, this);
				return;
			}

			base.SelectTarget(self, order, manager);
		}

		public override void Activate(Actor self, Order order, SupportPowerManager manager)
		{
			var targetPos = Info.TargetSelf
				? self.CenterPosition
				: (order.Target.Type != TargetType.Invalid ? order.Target.CenterPosition : self.CenterPosition);

			if (!Info.TargetSelf && IsTargetInhibited(self.World, self.Owner, targetPos))
				return;

			// Money.Amount / SW.Cost handling
			if (Info.MoneyAmount != 0)
			{
				var resources = self.Owner.PlayerActor.TraitOrDefault<PlayerResources>();
				if (resources != null)
				{
					if (Info.MoneyAmount < 0 && !resources.TakeCash(-Info.MoneyAmount, true))
						return;
					if (Info.MoneyAmount > 0)
						resources.GiveCash(Info.MoneyAmount);
				}
			}

			base.Activate(self, order, manager);
			ExecutePayload(self, targetPos, order.ExtraLocation);
		}

		public void ExecutePayload(Actor self, WPos targetPos, CPos extraLocation = default)
		{
			if (Info.PowerOutageDuration > 0)
				self.Owner.PlayerActor.TraitOrDefault<PowerManager>()?.TriggerPowerOutage(Info.PowerOutageDuration);

			if (Info.SWType == AresSuperweaponType.Nuke && TryLaunchPhysicalNuke(self, targetPos))
				return;

			if (Info.ImpactDelay > 0)
			{
				TrySpawnEffect(self.World, targetPos, Info.Animation, Info.AnimationSequence, Info.AnimationPalette);
				self.World.AddFrameEndTask(w => w.Add(new DelayedAction(Info.ImpactDelay, () =>
				{
					TrySpawnEffect(w, targetPos, Info.SecondaryAnimation, Info.AnimationSequence, Info.SecondaryAnimationPalette);
					PlayImpactSound(w, targetPos);
					ExecuteMode(self, targetPos, extraLocation);
				})));
				return;
			}

			PlayTargetAnimation(self.World, targetPos);
			PlayImpactSound(self.World, targetPos);
			ExecuteMode(self, targetPos, extraLocation);
		}

		bool TryLaunchPhysicalNuke(Actor self, WPos targetPos)
		{
			if (string.IsNullOrEmpty(Info.Weapon))
				return false;

			var world = self.World;
			if (!world.Map.Rules.Weapons.TryGetValue(Info.Weapon.ToLowerInvariant(), out var weapon))
				return false;

			var missileImg = Info.NukeMissileImage;
			if (string.IsNullOrEmpty(missileImg)
				|| !world.Map.Sequences.Images.Contains(missileImg)
				|| !world.Map.Sequences.HasSequence(missileImg, "up")
				|| !world.Map.Sequences.HasSequence(missileImg, "down"))
				return false;

			var palette = "player" + self.Owner.InternalName;
			var launchPos = self.CenterPosition + new WVec(0, 0, 512);
			var missile = new Ra2NukeLaunch(
				self.Owner, missileImg, weapon, palette, "up", "down",
				launchPos, targetPos, 15, false,
				null, Array.Empty<string>(), "effect", false, 0, 1);

			world.AddFrameEndTask(w => w.Add(missile));
			return true;
		}

		void ExecuteMode(Actor self, WPos targetPos, CPos extraLocation)
		{
			var world = self.World;
			switch (Info.SWType)
			{
				case AresSuperweaponType.UnitDelivery:
				case AresSuperweaponType.DropPod:
					ExecuteUnitDelivery(self, targetPos, isDropPod: Info.SWType == AresSuperweaponType.DropPod);
					break;

				case AresSuperweaponType.Protect:
					ExecuteProtect(self, targetPos);
					break;

				case AresSuperweaponType.Reveal:
				case AresSuperweaponType.SpyPlane:
					ExecuteReveal(self, targetPos);
					break;

				case AresSuperweaponType.ChronoSphere:
					ExecuteChronoSphere(self, targetPos, extraLocation);
					break;

				case AresSuperweaponType.LightningStorm:
					ExecuteLightningStorm(self, targetPos);
					break;

				case AresSuperweaponType.GeneticMutator:
					ExecuteGeneticMutator(self, targetPos);
					break;

				case AresSuperweaponType.PsychicDominator:
					ExecutePsychicDominator(self, targetPos);
					break;

				case AresSuperweaponType.Battery:
					ExecuteBattery(self, targetPos);
					break;

				case AresSuperweaponType.Nuke:
				case AresSuperweaponType.GenericWarhead:
				default:
					ExecuteGenericWarhead(self, targetPos);
					break;
			}
		}

		void PlayImpactSound(World world, WPos pos)
		{
			if (Info.ImpactSounds == null || Info.ImpactSounds.Length == 0)
				return;

			var clip = Info.ImpactSounds[world.SharedRandom.Next(Info.ImpactSounds.Length)];
			if (!string.IsNullOrEmpty(clip))
				Game.Sound.Play(SoundType.World, clip, pos);
		}

		void PlayTargetAnimation(World world, WPos pos)
		{
			TrySpawnEffect(world, pos, Info.Animation, Info.AnimationSequence, Info.AnimationPalette);
			TrySpawnEffect(world, pos, Info.SecondaryAnimation, Info.AnimationSequence, Info.SecondaryAnimationPalette);
		}

		void TrySpawnEffect(World world, WPos pos, string image, string sequence, string palette)
		{
			if (string.IsNullOrEmpty(image) || string.IsNullOrEmpty(sequence))
				return;

			var seqs = world.Map.Sequences;
			if (!seqs.Images.Contains(image) || !seqs.HasSequence(image, sequence))
				return;

			// Apply explicit SW.AnimationHeight above ground when requested; vertical depth clearance is baked into
			// the sequence's Offset.Z so domes, shields, and explosions never clip under terrain tiles.
			var zBoost = Info.AnimationHeight > 0 ? Info.AnimationHeight * 16 : 0;
			var animPos = zBoost > 0 ? pos + new WVec(0, 0, zBoost) : pos;
			var pal = string.IsNullOrEmpty(palette) ? "effect" : palette;
			world.AddFrameEndTask(w => w.Add(new SpriteEffect(animPos, w, image, sequence, pal)));
		}

		bool MatchesFilters(Actor activator, Actor candidate)
		{
			if (candidate == null || candidate.IsDead || !candidate.IsInWorld)
				return false;

			var rel = activator.Owner.RelationshipWith(candidate.Owner);
			if (!Info.AffectsHouse.HasRelationship(rel))
				return false;

			if (!Info.AffectsTarget.IsEmpty && !candidate.GetEnabledTargetTypes().Overlaps(Info.AffectsTarget))
				return false;

			return true;
		}

		void ExecuteGenericWarhead(Actor self, WPos targetPos)
		{
			var world = self.World;
			if (!string.IsNullOrEmpty(Info.Weapon)
				&& world.Map.Rules.Weapons.TryGetValue(Info.Weapon.ToLowerInvariant(), out var weapon))
			{
				world.AddFrameEndTask(w => weapon.Impact(Target.FromPos(targetPos), self));
				return;
			}

			if (Info.Damage == 0)
				return;

			foreach (var victim in world.FindActorsOnCircle(targetPos, Info.Range))
			{
				if (!MatchesFilters(self, victim))
					continue;

				victim.InflictDamage(self, new Damage(Info.Damage));
			}
		}

		string[] ResolveDeliverTypes(Actor self)
		{
			if (Info.FactionDeliverTypes != null && Info.FactionDeliverTypes.Count > 0 && self?.Owner?.Faction != null)
			{
				var internalName = self.Owner.Faction.InternalName;
				if (!string.IsNullOrEmpty(internalName))
				{
					foreach (var kv in Info.FactionDeliverTypes)
					{
						if (kv.Key.Equals(internalName, StringComparison.OrdinalIgnoreCase) && kv.Value is { Length: > 0 })
							return kv.Value;
					}
				}

				var side = self.Owner.Faction.Side;
				if (!string.IsNullOrEmpty(side))
				{
					foreach (var kv in Info.FactionDeliverTypes)
					{
						if (kv.Key.Equals(side, StringComparison.OrdinalIgnoreCase) && kv.Value is { Length: > 0 })
							return kv.Value;
					}
				}
			}

			return Info.DeliverTypes;
		}

		void ExecuteUnitDelivery(Actor self, WPos targetPos, bool isDropPod)
		{
			var deliverTypes = ResolveDeliverTypes(self);
			if (deliverTypes == null || deliverTypes.Length == 0)
				return;

			var world = self.World;
			var centerCell = Info.DeliverAtOwner ? self.Location : world.Map.CellContaining(targetPos);

			world.AddFrameEndTask(w =>
			{
				var cellOffsetIdx = 0;
				Actor nearestEnemy = null;
				if (Info.DeliverAtOwner)
				{
					var bestDist = long.MaxValue;
					foreach (var cand in w.Actors)
					{
						if (cand.IsDead || !cand.IsInWorld || cand.Owner.NonCombatant
							|| self.Owner.RelationshipWith(cand.Owner) != PlayerRelationship.Enemy)
							continue;
						var d2 = (cand.CenterPosition - self.CenterPosition).HorizontalLengthSquared;
						if (d2 < bestDist)
						{
							bestDist = d2;
							nearestEnemy = cand;
						}
					}
				}

				foreach (var rawType in deliverTypes)
				{
					if (string.IsNullOrWhiteSpace(rawType))
						continue;

					var actorType = rawType.Trim().ToLowerInvariant();
					if (!w.Map.Rules.Actors.TryGetValue(actorType, out var actorInfo))
						continue;

					var spawnCell = FindDeliveryCell(w, actorInfo, centerCell, cellOffsetIdx++);
					var init = new TypeDictionary
					{
						new OwnerInit(self.Owner),
						new LocationInit(spawnCell),
						new FacingInit(WAngle.FromFacing(128))
					};

					var spawned = w.CreateActor(actorType, init);
					if (spawned != null && Info.DeliverAtOwner && nearestEnemy != null && spawned.TraitOrDefault<Mobile>() != null)
					{
						var move = spawned.TraitOrDefault<IMove>();
						if (move != null)
							spawned.QueueActivity(false, move.MoveWithinRange(Target.FromActor(nearestEnemy), WDist.FromCells(1)));
					}

					if (isDropPod && spawned != null && Info.Damage > 0)
					{
						var podPos = w.Map.CenterOfCell(spawnCell);
						foreach (var victim in w.FindActorsOnCircle(podPos, WDist.FromCells(1)))
						{
							if (victim != spawned && MatchesFilters(self, victim))
								victim.InflictDamage(self, new Damage(Info.Damage));
						}
					}
				}
			});
		}

		static CPos FindDeliveryCell(World world, ActorInfo actorInfo, CPos center, int index)
		{
			var posInfo = actorInfo.TraitInfoOrDefault<IPositionableInfo>();
			var maxRadius = Math.Max(4, index + 2);
			var candidateIdx = 0;
			foreach (var cell in world.Map.FindTilesInAnnulus(center, 0, maxRadius, true))
			{
				if (!world.Map.Contains(cell))
					continue;

				if (posInfo != null && !posInfo.CanEnterCell(world, null, cell))
					continue;

				if (candidateIdx++ >= index)
					return cell;
			}

			return center;
		}

		void ExecuteProtect(Actor self, WPos targetPos)
		{
			var world = self.World;
			var duration = Math.Max(1, Info.Duration);
			foreach (var actor in world.FindActorsOnCircle(targetPos, Info.Range))
			{
				if (!MatchesFilters(self, actor))
					continue;

				var ext = actor.TraitsImplementing<ExternalCondition>()
					.FirstOrDefault(e => e.Info.Condition.Equals(Info.ProtectCondition, StringComparison.OrdinalIgnoreCase));
				if (ext != null && ext.CanGrantCondition(self))
				{
					ext.GrantCondition(actor, self, duration);
				}
				else
				{
					// Fallback: grant invulnerable AttachEffect if actor has RA2AttachEffectManager
					actor.TraitOrDefault<RA2AttachEffectManager>()?.Attach(new RA2AttachEffectSpec
					{
						Id = "sw-protect",
						Duration = duration,
						ArmorMultiplier = 1000,
						ImmuneToEMP = true,
						TintColor = Color.FromArgb(120, 220, 255)
					}, self);
				}
			}
		}

		void ExecuteReveal(Actor self, WPos targetPos)
		{
			var world = self.World;
			var duration = Math.Max(25, Info.Duration);
			var range = Info.Range.Length > 0 ? Info.Range : WDist.FromCells(8);

			world.AddFrameEndTask(w =>
			{
				var cells = Shroud.ProjectedCellsInRange(w.Map, targetPos, WDist.Zero, range).ToArray();
				var revealToken = new object();
				self.Owner.Shroud.AddSource(revealToken, Shroud.SourceType.Visibility, cells);
				w.Add(new DelayedAction(duration, () => self.Owner.Shroud.RemoveSource(revealToken)));
			});

			if (Info.SWType == AresSuperweaponType.SpyPlane)
			{
				if (Info.DeliverTypes != null && Info.DeliverTypes.Length > 0)
					ExecuteUnitDelivery(self, targetPos, isDropPod: false);

				if (!string.IsNullOrEmpty(Info.Weapon) || Info.Damage > 0)
					ExecuteGenericWarhead(self, targetPos);
			}
		}

		void ExecuteChronoSphere(Actor self, WPos targetPos, CPos extraLocation)
		{
			var world = self.World;
			var destCell = world.Map.CellContaining(targetPos);
			var sourcePos = extraLocation != CPos.Zero ? world.Map.CenterOfCell(extraLocation) : self.CenterPosition;
			if (extraLocation != CPos.Zero)
				TrySpawnEffect(world, sourcePos, Info.Animation, Info.AnimationSequence, Info.AnimationPalette);

			var units = world.FindActorsOnCircle(sourcePos, Info.Range)
				.Where(a => MatchesFilters(self, a) && a.TraitOrDefault<Mobile>() != null)
				.ToList();

			var idx = 0;
			foreach (var unit in units)
			{
				var targetCell = FindDeliveryCell(world, unit.Info, destCell, idx++);
				unit.TraitOrDefault<IPositionable>()?.SetPosition(unit, targetCell);
			}
		}

		void ExecuteLightningStorm(Actor self, WPos targetPos)
		{
			var world = self.World;
			var strikes = Math.Max(6, Info.Duration / 25);
			var radius = Math.Max(512, Info.Range.Length);
			var hasBolt = world.Map.Sequences.Images.Contains("wcbolt1") && world.Map.Sequences.HasSequence("wcbolt1", "idle");

			for (var i = 0; i < strikes; i++)
			{
				var delay = i * 16;
				var dx = world.SharedRandom.Next(-radius, radius + 1);
				var dy = world.SharedRandom.Next(-radius, radius + 1);
				var strikePos = targetPos + new WVec(dx, dy, 0);
				world.AddFrameEndTask(w => w.Add(new DelayedAction(delay, () =>
				{
					PlayTargetAnimation(w, strikePos);
					if (hasBolt)
						TrySpawnEffect(w, strikePos, "wcbolt1", "idle", "effect");
					ExecuteGenericWarhead(self, strikePos);
				})));
			}
		}

		void ExecuteGeneticMutator(Actor self, WPos targetPos)
		{
			var world = self.World;
			var victims = world.FindActorsOnCircle(targetPos, Info.Range)
				.Where(a => MatchesFilters(self, a))
				.ToList();

			var mutateType = (Info.MutateActor ?? "brute").Trim().ToLowerInvariant();
			var hasMutateActor = world.Map.Rules.Actors.ContainsKey(mutateType);

			world.AddFrameEndTask(w =>
			{
				foreach (var victim in victims)
				{
					if (victim.IsDead || !victim.IsInWorld)
						continue;

					var isInfantry = victim.GetEnabledTargetTypes().Contains("Infantry");
					if (isInfantry && hasMutateActor)
					{
						var cell = victim.Location;
						victim.Dispose();
						w.CreateActor(mutateType, new TypeDictionary
						{
							new OwnerInit(self.Owner),
							new LocationInit(cell),
							new FacingInit(WAngle.FromFacing(128))
						});
					}
					else if (Info.Damage > 0)
					{
						victim.InflictDamage(self, new Damage(Info.Damage));
					}
				}
			});
		}

		void ExecutePsychicDominator(Actor self, WPos targetPos)
		{
			var world = self.World;
			if (!string.IsNullOrEmpty(Info.Weapon)
				&& world.Map.Rules.Weapons.TryGetValue(Info.Weapon.ToLowerInvariant(), out var weapon))
			{
				world.AddFrameEndTask(w => weapon.Impact(Target.FromPos(targetPos), self));
			}

			var victims = world.FindActorsOnCircle(targetPos, Info.Range)
				.Where(a => MatchesFilters(self, a))
				.ToList();

			foreach (var victim in victims)
			{
				if (victim.IsDead || !victim.IsInWorld)
					continue;

				if (Info.Capture
					&& victim.Owner.RelationshipWith(self.Owner) == PlayerRelationship.Enemy
					&& victim.TraitOrDefault<Mobile>() != null
					&& !victim.GetEnabledTargetTypes().Contains("ImmuneToPsionics"))
				{
					var mc = victim.TraitOrDefault<MindControllable>();
					if (mc != null && !mc.IsTraitDisabled && !mc.IsTraitPaused)
						mc.SetPermanentMindControl(victim, self.Owner);
					else if (mc == null)
						victim.ChangeOwner(self.Owner);
				}
				else if (Info.Damage > 0)
				{
					victim.InflictDamage(self, new Damage(Info.Damage));
				}
			}
		}

		void ExecuteBattery(Actor self, WPos targetPos)
		{
			var world = self.World;
			var duration = Math.Max(100, Info.Duration);
			var targetNames = Info.OverpowerActors is { Length: > 0 }
				? new HashSet<string>(Info.OverpowerActors, StringComparer.OrdinalIgnoreCase)
				: null;

			var candidates = targetNames != null
				? world.Actors.Where(a => a.IsInWorld && !a.IsDead && a.Owner == self.Owner && targetNames.Contains(a.Info.Name)).ToList()
				: world.FindActorsOnCircle(targetPos, Info.Range).Where(a => a.IsInWorld && !a.IsDead && a.Owner == self.Owner).ToList();

			foreach (var tower in candidates)
			{
				tower.TraitOrDefault<RA2AttachEffectManager>()?.Attach(new RA2AttachEffectSpec
				{
					Id = "sw-battery-overpower",
					Duration = duration,
					FirepowerMultiplier = 150,
					ROFMultiplier = 65,
					ArmorMultiplier = 125,
					TintColor = Color.FromArgb(255, 220, 90)
				}, self);

				TrySpawnEffect(world, tower.CenterPosition, Info.Animation, Info.AnimationSequence, Info.AnimationPalette);
			}
		}
	}

	public sealed class AresSupportPowerInstance : SupportPowerInstance
	{
		readonly AresSuperweaponPowerInfo aresInfo;
		bool basePrereqsAvailable = true;

		public AresSupportPowerInstance(string key, AresSuperweaponPowerInfo info, SupportPowerManager manager)
			: base(key, info, manager)
		{
			aresInfo = info;
		}

		public override void PrerequisitesAvailable(bool available)
		{
			basePrereqsAvailable = available;
			base.PrerequisitesAvailable(available);
		}

		public override void Tick()
		{
			var owner = Manager.Self.Owner;
			var samplePower = Instances.OfType<AresSuperweaponPower>().FirstOrDefault();
			var auxOk = samplePower == null || samplePower.AreAuxConditionsMet(owner);
			base.PrerequisitesAvailable(basePrereqsAvailable && auxOk);
			base.Tick();
		}

		public override void Activate(Order order)
		{
			if (!Ready)
				return;

			var owner = Manager.Self.Owner;
			var samplePower = Instances.OfType<AresSuperweaponPower>()
				.FirstOrDefault(p => !p.IsTraitDisabled && !p.IsTraitPaused);
			if (samplePower == null)
				return;

			if (!samplePower.AreAuxConditionsMet(owner))
				return;

			if (!samplePower.CanAfford(owner))
				return;

			if (order.Target.Type != TargetType.Invalid
				&& samplePower.IsTargetInhibited(Manager.Self.World, owner, order.Target.CenterPosition))
				return;

			base.Activate(order);
		}
	}

	sealed class SelectAresChronoSourceTarget : OrderGenerator
	{
		readonly string order;
		readonly SupportPowerManager manager;
		readonly AresSuperweaponPower power;

		public SelectAresChronoSourceTarget(string order, SupportPowerManager manager, AresSuperweaponPower power)
		{
			this.order = order;
			this.manager = manager;
			this.power = power;
		}

		protected override IEnumerable<Order> OrderInner(World world, CPos cell, int2 worldPixel, MouseInput mi)
		{
			if (mi.Button == MouseButton.Right)
			{
				world.CancelInputMode();
				yield break;
			}

			if (mi.Button == MouseButton.Left)
				world.OrderGenerator = new SelectAresChronoDestTarget(order, manager, power, cell);
		}

		protected override void Tick(World world)
		{
			if (!manager.Powers.ContainsKey(order))
				world.CancelInputMode();
		}

		protected override IEnumerable<IRenderable> Render(WorldRenderer wr, World world) => Array.Empty<IRenderable>();
		protected override IEnumerable<IRenderable> RenderAboveShroud(WorldRenderer wr, World world) => Array.Empty<IRenderable>();

		protected override IEnumerable<IRenderable> RenderAnnotations(WorldRenderer wr, World world)
		{
			var cell = wr.Viewport.ViewToWorld(Viewport.LastMousePos);
			var pos = world.Map.CenterOfCell(cell);
			yield return new RangeCircleAnnotationRenderable(
				pos, power.Info.Range, 0, Color.FromArgb(200, 80, 220, 255), 2, Color.FromArgb(60, 80, 220, 255), 1);
		}

		protected override string GetCursor(World world, CPos cell, int2 worldPixel, MouseInput mi) => power.Info.Cursor;
	}

	sealed class SelectAresChronoDestTarget : OrderGenerator
	{
		readonly string order;
		readonly SupportPowerManager manager;
		readonly AresSuperweaponPower power;
		readonly CPos sourceCell;

		public SelectAresChronoDestTarget(string order, SupportPowerManager manager, AresSuperweaponPower power, CPos sourceCell)
		{
			this.order = order;
			this.manager = manager;
			this.power = power;
			this.sourceCell = sourceCell;
		}

		protected override IEnumerable<Order> OrderInner(World world, CPos cell, int2 worldPixel, MouseInput mi)
		{
			if (mi.Button == MouseButton.Right)
			{
				world.CancelInputMode();
				yield break;
			}

			if (mi.Button == MouseButton.Left)
			{
				world.CancelInputMode();
				yield return new Order(order, manager.Self, Target.FromCell(world, cell), false)
				{
					ExtraLocation = sourceCell,
					SuppressVisualFeedback = true
				};
			}
		}

		protected override void Tick(World world)
		{
			if (!manager.Powers.ContainsKey(order))
				world.CancelInputMode();
		}

		protected override IEnumerable<IRenderable> Render(WorldRenderer wr, World world) => Array.Empty<IRenderable>();
		protected override IEnumerable<IRenderable> RenderAboveShroud(WorldRenderer wr, World world) => Array.Empty<IRenderable>();

		protected override IEnumerable<IRenderable> RenderAnnotations(WorldRenderer wr, World world)
		{
			yield return new RangeCircleAnnotationRenderable(
				world.Map.CenterOfCell(sourceCell), power.Info.Range, 0, Color.FromArgb(200, 80, 220, 255), 2, Color.FromArgb(60, 80, 220, 255), 1);
			var destCell = wr.Viewport.ViewToWorld(Viewport.LastMousePos);
			yield return new RangeCircleAnnotationRenderable(
				world.Map.CenterOfCell(destCell), power.Info.Range, 0, Color.FromArgb(200, 120, 255, 160), 2, Color.FromArgb(60, 120, 255, 160), 1);
		}

		protected override string GetCursor(World world, CPos cell, int2 worldPixel, MouseInput mi) => power.Info.Cursor;
	}
}
