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
using OpenRA.Activities;
using OpenRA.Mods.Cnc.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cnc.Activities
{
	public class Teleport : Activity
	{
		readonly Actor teleporter;
		readonly int? maximumDistance;
		readonly bool killOnFailure;
		readonly bool killAtDestination;
		readonly BitSet<DamageType> killDamageTypes;
		CPos destination;
		readonly bool killCargo;
		readonly bool screenFlash;
		readonly string sound;
		readonly int delay;
		readonly Action<Actor> onStarted;
		readonly Action<Actor, bool> onCompleted;
		public bool UseRa2DestinationRules { private get; init; }
		public CPos SourceCell { private get; init; }
		public HashSet<Actor> WarpingOutActors { private get; init; }
		public HashSet<CPos> ClaimedDestinations { private get; init; }
		public bool IsNaval { private get; init; }
		public bool Drowns { private get; init; }
		int ticks;
		bool started;
		bool teleported;
		bool ra2TelefragDone;

		public Teleport(Actor teleporter, CPos destination, int? maximumDistance,
			bool killCargo, bool screenFlash, string sound, bool interruptable = true,
			bool killOnFailure = false, BitSet<DamageType> killDamageTypes = default,
			int delay = 0, Action<Actor> onStarted = null, Action<Actor, bool> onCompleted = null, bool killAtDestination = false)
		{
			var max = teleporter.World.Map.Grid.MaximumTileSearchRange;
			if (maximumDistance > max)
				throw new InvalidOperationException($"Teleport distance cannot exceed the value of MaximumTileSearchRange ({max}).");

			this.teleporter = teleporter;
			this.destination = destination;
			this.maximumDistance = maximumDistance;
			this.killCargo = killCargo;
			this.screenFlash = screenFlash;
			this.sound = sound;
			this.killOnFailure = killOnFailure;
			this.killAtDestination = killAtDestination;
			this.killDamageTypes = killDamageTypes;
			this.delay = delay;
			this.onStarted = onStarted;
			this.onCompleted = onCompleted;

			if (!interruptable)
				IsInterruptible = false;
		}

		public override bool Tick(Actor self)
		{
			if (self.IsDead || self.Disposed)
			{
				WarpingOutActors?.Remove(self);
				return true;
			}

			var cs = self.TraitOrDefault<Chronoshiftable>();
			if ((cs != null && cs.IsBlocked(self)) || self.IsConditionActive("invulnerability"))
			{
				WarpingOutActors?.Remove(self);
				return true;
			}

			if (!started)
			{
				started = true;
				onStarted?.Invoke(self);
			}

			if (ticks++ < delay)
				return false;

			if (UseRa2DestinationRules)
				return TickRa2Chronoshift(self);

			var pc = self.TraitOrDefault<PortableChrono>();
			if (teleporter == self && pc != null && (!pc.CanTeleport || IsCanceling))
			{
				if (killOnFailure)
					self.Kill(teleporter, killDamageTypes);

				return true;
			}

			var bestCell = killAtDestination ? destination : ChooseBestDestinationCell(self, destination);
			if (bestCell == null)
			{
				if (killOnFailure)
					self.Kill(teleporter, killDamageTypes);

				return true;
			}

			destination = bestCell.Value;
			var sourcePosition = self.CenterPosition;

			Game.Sound.Play(SoundType.World, sound, self.CenterPosition);
			Game.Sound.Play(SoundType.World, sound, self.World.Map.CenterOfCell(destination));

			if (self.OccupiesSpace is Mobile mobile)
			{
				var subCell = mobile.GetAvailableSubCell(destination, SubCell.Any, self);
				if (subCell != SubCell.Invalid)
					mobile.SetPosition(self, destination, subCell);
				else
					self.Trait<IPositionable>().SetPosition(self, destination);
			}
			else
				self.Trait<IPositionable>().SetPosition(self, destination);
			self.Generation++;
			teleported = true;

			if (killCargo)
			{
				var cargo = self.TraitOrDefault<Cargo>();
				if (cargo != null && teleporter != null)
				{
					while (!cargo.IsEmpty())
					{
						var a = cargo.Unload(self);

						// Kill all the units that are unloaded into the void
						// Kill() handles kill and death statistics
						a.Kill(teleporter);
					}
				}
			}

			// Consume teleport charges if this wasn't triggered via chronosphere
			if (teleporter == self)
				pc?.OnTeleport(sourcePosition);

			// Trigger screen desaturate effect
			if (screenFlash)
				foreach (var a in self.World.ActorsWithTrait<ChronoshiftPaletteEffect>())
					a.Trait.Enable();

			if (teleporter != null && self != teleporter && !teleporter.Disposed)
			{
				var building = teleporter.TraitsImplementing<WithSpriteBody>().FirstEnabledConditionalTraitOrDefault();
				if (building != null && !teleporter.TraitsImplementing<WithSupportPowerActivationOverlay>().Any() && building.DefaultAnimation.HasSequence("active"))
					building.PlayCustomAnimation(teleporter, "active");
			}

			if (killAtDestination)
			{
				started = false;
				onCompleted?.Invoke(self, true);
				self.Kill(teleporter, killDamageTypes);
			}

			return true;
		}

		bool TickRa2Chronoshift(Actor self)
		{
			var arrivingMobile = self.OccupiesSpace as Mobile;
			var arrivingSubCell = arrivingMobile != null && arrivingMobile.Info.LocomotorInfo.SharesCell
				? arrivingMobile.FromSubCell
				: SubCell.FullCell;

			// Phase 1: Classify and telefrag destination occupants
			// BEFORE moving any arriving unit in the Chronosphere batch so death-weapon splash from
			// telefragged victims (e.g. Apocalypse, Kirov, Ivan IFV) never hits already-arrived teammates.
			if (!ra2TelefragDone)
			{
				if (self.World.Map.ContainsPlayableCell(destination))
				{
					Ra2ChronoshiftLogic.ClassifyOccupants(
						self.World, self, destination, arrivingSubCell, WarpingOutActors,
						out var victims, out var blockedByNonFoot);

					KillTelefragVictims(victims);

					if (blockedByNonFoot)
					{
						var relocated = Ra2ChronoshiftLogic.FindNearbyLocation(
							self.World, self, SourceCell, destination, WarpingOutActors, ClaimedDestinations);

						if (relocated == null)
						{
							// classic RA2 returns dummy (0,0) outside usable map -> unit dies on arrival.
							WarpingOutActors?.Remove(self);
							Game.Sound?.Play(SoundType.World, sound, self.CenterPosition);
							KillWithChronoCollision(self, false);
							return true;
						}

						destination = relocated.Value;
						ClaimedDestinations?.Add(destination);

						// Matches State 3 re-calling on the relocated destination cell.
						Ra2ChronoshiftLogic.ClassifyOccupants(
							self.World, self, destination, arrivingSubCell, WarpingOutActors,
							out var relocatedVictims, out _);
						KillTelefragVictims(relocatedVictims);
					}
				}

				ra2TelefragDone = true;
				return false;
			}

			// Phase 2: All batch telefrag victims are already dead;
			// now move the arriving unit onto its final destination and validate terrain lethality.
			WarpingOutActors?.Remove(self);

			var outcome = Ra2ChronoshiftLogic.EvaluateArrival(self.World, self, destination, IsNaval, Drowns);
			var isLethal = outcome != Ra2ChronoshiftArrivalOutcome.Survive;

			if (!self.World.Map.ContainsPlayableCell(destination))
			{
				Game.Sound?.Play(SoundType.World, sound, self.CenterPosition);
				KillWithChronoCollision(self, false);
				return true;
			}

			Game.Sound?.Play(SoundType.World, sound, self.CenterPosition);
			Game.Sound?.Play(SoundType.World, sound, self.World.Map.CenterOfCell(destination));

			var positionable = self.Trait<IPositionable>();
			if (arrivingMobile != null)
				arrivingMobile.SetPosition(self, destination, arrivingSubCell, notifyFinishedMoving: !isLethal);
			else
				positionable.SetPosition(self, destination);

			self.Generation++;
			teleported = true;

			if (killCargo)
			{
				var cargo = self.TraitOrDefault<Cargo>();
				if (cargo != null && teleporter != null)
				{
					while (!cargo.IsEmpty())
					{
						var a = cargo.Unload(self);
						a.Kill(teleporter);
					}
				}
			}

			if (screenFlash)
				foreach (var a in self.World.ActorsWithTrait<ChronoshiftPaletteEffect>())
					a.Trait.Enable();

			if (teleporter != null && self != teleporter && !teleporter.Disposed)
			{
				var building = teleporter.TraitsImplementing<WithSpriteBody>().FirstEnabledConditionalTraitOrDefault();
				if (building != null && !teleporter.TraitsImplementing<WithSupportPowerActivationOverlay>().Any() && building.DefaultAnimation.HasSequence("active"))
					building.PlayCustomAnimation(teleporter, "active");
			}

			if (isLethal)
				KillWithChronoCollision(self, true);

			return true;
		}

		void KillTelefragVictims(List<Actor> victims)
		{
			if (victims == null)
				return;

			foreach (var victim in victims)
			{
				if (!victim.IsDead && !victim.Disposed)
					victim.Kill(teleporter, killDamageTypes);
			}
		}

		void KillWithChronoCollision(Actor self, bool completedTeleport)
		{
			started = false;
			onCompleted?.Invoke(self, completedTeleport);
			var collisionToken = self.GrantCondition("chronoshift-collision");
			self.Kill(teleporter, killDamageTypes);
			if (collisionToken != Actor.InvalidConditionToken)
				self.RevokeCondition(collisionToken);
		}

		protected override void OnLastRun(Actor self)
		{
			WarpingOutActors?.Remove(self);
			if (started)
				onCompleted?.Invoke(self, teleported);
			started = false;
		}

		protected override void OnActorDispose(Actor self)
		{
			WarpingOutActors?.Remove(self);
			if (started)
				onCompleted?.Invoke(self, false);
			started = false;
		}

		CPos? ChooseBestDestinationCell(Actor self, CPos destination)
		{
			if (teleporter == null)
				return null;

			var restrictTo = maximumDistance == null ? null : self.World.Map.FindTilesInCircle(self.Location, maximumDistance.Value);

			if (maximumDistance != null)
				destination = restrictTo.MinBy(x => (x - destination).LengthSquared);

			var pos = self.Trait<IPositionable>();
			var mobile = self.OccupiesSpace as Mobile;
			bool CanOccupy(CPos tile)
			{
				if (!pos.CanEnterCell(tile, self))
					return false;

				return mobile == null || mobile.GetAvailableSubCell(tile, SubCell.Any, self) != SubCell.Invalid;
			}

			if (CanOccupy(destination) && teleporter.Owner.Shroud.IsExplored(destination))
				return destination;

			var max = maximumDistance != null ? maximumDistance.Value : teleporter.World.Map.Grid.MaximumTileSearchRange;
			foreach (var tile in self.World.Map.FindTilesInCircle(destination, max))
			{
				if (teleporter.Owner.Shroud.IsExplored(tile)
					&& (restrictTo == null || restrictTo.Contains(tile))
					&& CanOccupy(tile))
					return tile;
			}

			return null;
		}
	}
}
