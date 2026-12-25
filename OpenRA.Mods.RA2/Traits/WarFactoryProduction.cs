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
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public class WarFactoryProductionInfo : ProductionInfo
	{
		public override object Create(ActorInitializer init) { return new WarFactoryProduction(init, this); }
	}

	public class WarFactoryProduction : Production, ITick
	{
		// RA2 1.006: direction table, BuildingClass exit clearance.
		static readonly CVec[] Directions =
		{
			new(0, -1), new(1, -1), new(1, 0), new(1, 1),
			new(0, 1), new(-1, 1), new(-1, 0), new(-1, -1)
		};

		// RA2 1.006 BuildingClass::Mission_Guard: [Guard] Rate=.030 (27 frames) * 3 = 81 + random(0..2).
		int guardClearTicks;

		public WarFactoryProduction(ActorInitializer init, WarFactoryProductionInfo info) : base(init, info) { }

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled || IsTraitPaused)
				return;

			if (--guardClearTicks > 0)
				return;

			guardClearTicks = 81 + self.World.SharedRandom.Next(3);
			foreach (var exit in self.Exits())
			{
				var cell = self.Location + exit.Info.ExitCell;
				if (self.World.ActorMap.GetActorsAt(cell).Any(a => a != self && !a.IsDead && a.AppearsFriendlyTo(self)
					&& a.OccupiesSpace is Mobile && !IsLeavingFactory(a)))
					ClearExit(self, cell);
			}
		}

		public static bool ShouldScatterBlocker(int distance, bool leavingFactory, int heightDifference)
		{
			// rules.ini CloseEnough=2.25 cells; DriveLocomotion also clears obstructions across two height levels.
			return leavingFactory || distance >= 576 || Math.Abs(heightDifference) >= 208;
		}

		protected override WVec GetSpawnOffset(Actor self, ActorInfo producee, ExitInfo exitinfo)
		{
			// Aircraft produced from War Factories (Kirov, Night Hawk, Floating Disc) rise from the center of the open bay,
			// sandwiched between the back interior overlay (UnderRoofDoorAnim) and front wall overlay (RoofDeployingAnim).
			if (producee.HasTraitInfo<AircraftInfo>())
				return WVec.Zero;

			return base.GetSpawnOffset(self, producee, exitinfo);
		}

		protected override void QueueProductionMove(Actor self, Actor newUnit, IMove move, List<CPos> exitLocations)
		{
			// BuildingClass::Mission_Unload: clear the door (4,1) before following the rally order.
			if (newUnit.OccupiesSpace is Mobile mobile)
			{
				newUnit.QueueActivity(mobile.WrapMove(new FactoryMove(newUnit, self.Location + new CVec(5, 1), true)));
				// Harvesters auto-harvest after clearing the factory door rather than driving to a combat rally point.
				if (newUnit.Info.HasTraitInfo<HarvesterInfo>())
					return;

				// The default production move would return a ground unit to the door when no rally is set.
				if (Rally == null || Rally.Path.Count == 0) return;
			}
			base.QueueProductionMove(self, newUnit, move, exitLocations);
		}

		// UnitClass::Scatter: one clockwise pass, preferring unobscured cells.
		public static JumpjetPosition? ScatterDestination(JumpjetPosition point, JumpjetPosition reference, int random,
			Func<JumpjetPosition, bool> canEnter, Func<JumpjetPosition, bool> preferred)
		{
			var direction = ((((JumpjetLocomotion.Direction(reference, point) >> 12) + 1) >> 1) + random - 1) & 7;
			JumpjetPosition? fallback = null;
			for (var i = 0; i < 8; i++)
			{
				var d = Directions[(direction + i) & 7];
				var p = new JumpjetPosition((point.X / 256 + d.X) * 256 + 128, (point.Y / 256 + d.Y) * 256 + 128, 0);
				if (!canEnter(p)) continue;
				if (preferred(p)) return p;
				fallback ??= p;
			}

			return fallback;
		}

		protected override Exit SelectExit(Actor self, ActorInfo producee, string productionType, Func<Exit, bool> p)
		{
			return base.SelectExit(self, producee, productionType, exit =>
			{
				var cell = self.Location + exit.Info.ExitCell;
				// The original only scatters the surrounding cells when the door itself is occupied.
				if (self.World.ActorMap.GetActorsAt(cell).Any(a => a != self && !a.IsDead && a.OccupiesSpace is Mobile))
					ClearExit(self, cell);

				var mobile = producee.TraitInfoOrDefault<MobileInfo>();
				return mobile == null || mobile.CanEnterCell(self.World, self, cell, ignoreActor: self);
			});
		}

		internal static void ClearExit(Actor factory, CPos cell)
		{
			Scatter(factory, cell, null);
			foreach (var direction in Directions)
				Scatter(factory, cell + direction, cell);
		}

		internal static bool HasActiveExitTraffic(Actor factory)
		{
			if (factory == null || factory.IsDead || !factory.IsInWorld)
				return false;

			var world = factory.World;
			foreach (var exit in factory.Exits())
			{
				var door = factory.Location + exit.Info.ExitCell;
				if (CellHasMovingFriendly(world, factory, door))
					return true;

				foreach (var d in Directions)
					if (CellHasMovingFriendly(world, factory, door + d))
						return true;
			}

			return false;
		}

		static bool CellHasMovingFriendly(World world, Actor factory, CPos cell)
		{
			foreach (var actor in world.ActorMap.GetActorsAt(cell))
			{
				if (actor == factory || actor.IsDead || !actor.AppearsFriendlyTo(factory))
					continue;

				if (actor.OccupiesSpace is Mobile mobile && (mobile.IsLeaving() || HasFactoryMove(actor)))
					return true;
			}

			return false;
		}

		internal static void TriggerBlockedExplosion(Actor factory)
		{
			if (factory == null || factory.IsDead || !factory.IsInWorld)
				return;

			var exit = factory.Exits().FirstOrDefault();
			var pos = exit != null
				? factory.World.Map.CenterOfCell(factory.Location + exit.Info.ExitCell)
				: factory.CenterPosition;

			factory.World.AddFrameEndTask(w =>
			{
				if (w.Map.Sequences.HasSequence("explosion", "medium_explosion"))
					w.Add(new SpriteEffect(pos, w, "explosion", "medium_explosion", "effect"));
				Game.Sound.Play(SoundType.World, "gexp14a.wav", pos);
			});
		}

		static bool HasFactoryMove(Actor actor)
		{
			return actor.CurrentActivity != null && actor.CurrentActivity.ActivitiesImplementing<FactoryMove>().Any();
		}

		static bool IsLeavingFactory(Actor actor)
		{
			return actor.CurrentActivity != null && actor.CurrentActivity.ActivitiesImplementing<FactoryMove>().Any(m => m.LeavingFactory);
		}

		static void Scatter(Actor factory, CPos cell, CPos? reference)
		{
			var world = factory.World;
			var map = world.Map;
			foreach (var actor in world.ActorMap.GetActorsAt(cell).ToArray())
			{
				// RA2 1.006 -> CellClass::Incoming(forced=1, nokidding=1) -> UnitClass::Scatter:
				// Forced scatter overrides MissionControl.Scatter=no (e.g. [Harvest]) and non-idle missions,
				// skipping only deploying units, units already leaving/scattering, and dumping harvesters on adjacent cells.
				if (actor == factory || actor.IsDead || !actor.AppearsFriendlyTo(factory)
					|| actor.OccupiesSpace is not Mobile mobile || mobile.IsTraitDisabled || mobile.IsTraitPaused || mobile.IsImmovable
					|| mobile.IsLeaving() || HasFactoryMove(actor)
					|| (actor.CurrentActivity != null && actor.CurrentActivity.ActivitiesImplementing<Transform>().Any())
					|| (reference.HasValue && actor.CurrentActivity != null && actor.CurrentActivity.ActivitiesImplementing<DeliverResources>().Any()))
					continue;

				CPos Cell(JumpjetPosition pos) { return new CPos(pos.X / 256, pos.Y / 256, mobile.ToCell.Layer); }
				bool CanEnter(JumpjetPosition pos) { return mobile.CanEnterCell(Cell(pos)) && mobile.CanStayInCell(Cell(pos)); }
				int Level(JumpjetPosition pos) { return map.Height[map.Clamp(Cell(pos))]; }
				bool Bridge(JumpjetPosition pos) { return (JumpjetBridgeMap.For(world).Flags(Cell(pos)) & 0x100) != 0; }
				bool Preferred(JumpjetPosition pos)
				{
					return JumpjetCellPosition.ProjectedCell(pos, Level, Bridge,
						(JumpjetBridgeMap.For(world).Flags(Cell(pos)) & 0x1000) != 0).SameCell(pos);
				}

				var point = Rocketeer.FromWorld(actor.CenterPosition);
				// A null reference uses the original bounded Nearby_Location search, not a nudge chain.
				var destination = reference.HasValue
					? ScatterDestination(point, new JumpjetPosition(reference.Value.X * 256 + 128, reference.Value.Y * 256 + 128, 0),
						world.SharedRandom.Next(3), CanEnter, Preferred)
					: JumpjetCellPosition.Nearby(point, world.WorldTick, map.MapSize.X + map.MapSize.Y, CanEnter, Preferred);
				if (destination.HasValue)
				{
					var resumeHarvest = actor.TraitOrDefault<Harvester>() != null
						&& actor.CurrentActivity != null
						&& actor.CurrentActivity.ActivitiesImplementing<FindAndDeliverResources>().Any();
					actor.QueueActivity(false, mobile.WrapMove(new FactoryMove(actor, Cell(destination.Value), false)));
					if (resumeHarvest)
						actor.QueueActivity(true, new FindAndDeliverResources(actor));
				}
			}

		}

		sealed class FactoryMove : Move
		{
			readonly bool leavingFactory;
			int stationaryWait = 10;

			public bool LeavingFactory => leavingFactory;

			public FactoryMove(Actor self, CPos destination, bool leavingFactory) : base(self, destination)
			{
				this.leavingFactory = leavingFactory;
			}

			protected override int MovementSpeedForCell(CPos cell)
			{
				// Mission_Unload sets the exiting unit's speed multiplier to 0.5.
				var speed = base.MovementSpeedForCell(cell);
				return leavingFactory ? speed / 2 : speed;
			}

			protected override (CPos Cell, SubCell SubCell)? PopPath(Actor self)
			{
				if (path.Count == 0 || !Util.AreAdjacentCells(mobile.ToCell, path[^1]) || mobile.CanEnterCell(path[^1]))
				{
					stationaryWait = 10;
					return base.PopPath(self);
				}
				var blockers = self.World.ActorMap.GetActorsAt(path[^1]).Where(a => a != self && !a.IsDead).ToArray();
				if (blockers.Length == 0 || blockers.Any(a => a.OccupiesSpace is not Mobile || !a.AppearsFriendlyTo(self)))
					return base.PopPath(self);

				// DriveLocomotion: abort near the destination unless still in radio contact with the factory.
				var point = Rocketeer.FromWorld(self.CenterPosition);
				var dx = point.X - (Destination.Value.X * 256 + 128);
				var dy = point.Y - (Destination.Value.Y * 256 + 128);
				var destination = Destination.Value.Layer == 0 ? self.World.Map.CenterOfCell(Destination.Value)
					: self.World.GetCustomMovementLayers()[Destination.Value.Layer].CenterOfCell(Destination.Value);
				var dz = point.Z - Rocketeer.FromWorld(destination).Z;
				if (!ShouldScatterBlocker((int)JumpjetMath.Sqrt((double)dx * dx + (double)dy * dy + (double)dz * dz), leavingFactory, dz))
				{
					path.Clear();
					return null;
				}

				// asks only the blocked cell to scatter with an empty reference.
				Scatter(self, path[^1], null);
				// bounded waiting lets stationary traffic cycles become idle and clearable again.
				if (blockers.Any(a => ((Mobile)a.OccupiesSpace).IsLeaving())) stationaryWait = 10;
				else if (stationaryWait-- == 0) path.Clear();
				return null;
			}
		}
	}
}
