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
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cnc.Traits
{
	public enum Ra2ChronoshiftArrivalOutcome
	{
		Survive,
		Drown,
		Kill
	}

	/// <summary>
	/// Red Alert 2 1.006 Chronosphere / Chronoshift destination selection, occupant handling,
	/// Nearby_Location relocation, and arrival validation logic (classic RA2 behavior).
	/// </summary>
	public static class Ra2ChronoshiftLogic
	{
		/// <summary>
		/// Maximum Chebyshev search radius in MapClass::Nearby_Location.
		/// </summary>
		public const int NearbyLocationMaxRadius = 32;

		/// <summary>
		/// Maximum candidate buffer size in MapClass::Nearby_Location.
		/// </summary>
		public const int NearbyLocationMaxCandidates = 24;

		/// <summary>
		/// Exact 3x3 offset table used by SuperClass::Place in RA2 1.006 (classic RA2 placement order).
		/// </summary>
		public static readonly CVec[] ChronosphereOffsets =
		{
			new(0, 0),
			new(1, 0),
			new(1, -1),
			new(0, -1),
			new(-1, -1),
			new(-1, 0),
			new(-1, 1),
			new(0, 1),
			new(1, 1),
		};

		/// <summary>
		/// Collects eligible ground/naval mobile actors in the 3x3 area around <paramref name="sourceCenter"/>
		/// in exact RA2 1.006 offset order.
		/// </summary>
		public static List<Actor> GetSourceActorsInRa2Order(World world, CPos sourceCenter)
		{
			var ordered = new List<Actor>();
			var seen = new HashSet<Actor>();
			var groundCenter = new CPos(sourceCenter.X, sourceCenter.Y, 0);

			foreach (var offset in ChronosphereOffsets)
			{
				var cell = groundCenter + offset;
				if (!world.Map.Contains(cell))
					continue;

				var queryCell = HasActiveElevatedBridge(world, cell)
					? new CPos(cell.X, cell.Y, CustomMovementLayerType.ElevatedBridge)
					: cell;

				foreach (var actor in world.ActorMap.GetActorsAt(queryCell))
				{
					if (actor == null || actor.IsDead || actor.Disposed || !seen.Add(actor))
						continue;

					// FootClass only (Buildings / Terrain skipped); skip airborne units (IsInAir).
					if (actor.OccupiesSpace is not Mobile)
						continue;

					if (IsAirborne(world, actor))
						continue;

					ordered.Add(actor);
				}
			}

			return ordered;
		}

		/// <summary>
		/// Computes a unit's destination cell from the source/target Chronosphere centers,
		/// preserving formation offset and placing on an elevated bridge if present.
		/// </summary>
		public static CPos ResolveDestinationCell(World world, CPos sourceCenter, CPos destCenter, CPos unitLocation)
		{
			var dx = unitLocation.X - sourceCenter.X;
			var dy = unitLocation.Y - sourceCenter.Y;
			var dest = new CPos(destCenter.X + dx, destCenter.Y + dy, 0);

			if (world.Map.Contains(dest) && HasActiveElevatedBridge(world, dest))
				return new CPos(dest.X, dest.Y, CustomMovementLayerType.ElevatedBridge);

			return dest;
		}

		/// <summary>
		/// Classifies occupants at <paramref name="destCell"/> according to TeleportLocomotionClass:::
		/// - Foot occupants (own, allied, enemy) are marked as telefrag victims (except two infantry on different subcells).
		/// - Non-foot occupants (Buildings, Trees, Rocks — own, allied, enemy) set <paramref name="blockedByNonFoot"/>
		///   without damaging the building, triggering Nearby_Location relocation.
		/// - Walls (OverlayType in RA2 1.006) are not treated as BuildingClass blockers here and are validated on arrival.
		/// </summary>
		public static void ClassifyOccupants(
			World world,
			Actor arrivingActor,
			CPos destCell,
			SubCell arrivingSubCell,
			IReadOnlySet<Actor> warpingOutActors,
			out List<Actor> victims,
			out bool blockedByNonFoot)
		{
			List<Actor> foundVictims = null;
			var blocked = false;

			var arrivingIsInfantry = arrivingActor.OccupiesSpace is Mobile arrivingMobile && arrivingMobile.Info.LocomotorInfo.SharesCell;
			var seen = new HashSet<Actor>();

			void InspectOccupant(Actor occupant)
			{
				if (occupant == null || occupant == arrivingActor || occupant.IsDead || occupant.Disposed)
					return;

				if (!seen.Add(occupant))
					return;

				if (warpingOutActors != null && warpingOutActors.Contains(occupant))
					return;

				// Check if occupant is FootClass (Mobile in OpenRA).
				if (occupant.OccupiesSpace is Mobile occMobile)
				{
					// Infantry-on-infantry only telefrags if exact subcell matches.
					if (arrivingIsInfantry && occMobile.Info.LocomotorInfo.SharesCell)
					{
						var sameSubCell = occMobile.FromSubCell == arrivingSubCell || occMobile.ToSubCell == arrivingSubCell;
						if (!sameSubCell)
							return;
					}

					foundVictims ??= new List<Actor>();
					foundVictims.Add(occupant);
					return;
				}

				// Ignore airborne aircraft.
				if (occupant.OccupiesSpace is Aircraft)
					return;

				// Walls are OverlayType in RA2 1.006 (not BuildingClass), so they do not trigger Nearby_Location.
				if (IsWallActor(occupant))
					return;

				// Non-foot ground occupant (Building, Tree, Rock, etc.) sets blocked=1 without taking damage.
				if (occupant.OccupiesSpace is Building)
					blocked = true;
			}

			if (world.Map.Contains(destCell))
			{
				foreach (var a in world.ActorMap.GetActorsAt(destCell))
					InspectOccupant(a);

				// Include passable building footprint cells (e.g., Service Depot '=') which live in BuildingInfluence
				// just as RA2 Place_Down links BuildingClass* on every cell of Occupy_List.
				if (destCell.Layer == 0)
				{
					var bi = world.WorldActor?.TraitOrDefault<BuildingInfluence>();
					if (bi != null)
						foreach (var building in bi.GetBuildingsAt(destCell))
							InspectOccupant(building);
				}
			}

			victims = foundVictims;
			blockedByNonFoot = blocked;
		}

		/// <summary>
		/// Exact deterministic port of MapClass::Nearby_Location called
		/// TeleportLocomotionClass:: when a Chronoshift destination
		/// is blocked by a Building/Terrain object.
		/// Searches expanding Chebyshev square rings r = 0..min(32, MapW + MapH) - 1, checks
		/// SpeedType=Track passability, empty occupancy, and source-cell zone connectivity, splits
		/// candidates into non-cliff-occluded vs cliff-occluded, and picks deterministically via
		/// WorldTick % count.
		/// </summary>
		public static CPos? FindNearbyLocation(
			World world,
			Actor arrivingActor,
			CPos sourceCell,
			CPos destCell,
			IReadOnlySet<Actor> warpingOutActors,
			IReadOnlySet<CPos> claimedDestinations = null)
		{
			var map = world.Map;
			var maxRadius = Math.Min(NearbyLocationMaxRadius, map.MapSize.X + map.MapSize.Y);
			if (maxRadius <= 0)
				return null;

			var arrivingMobile = arrivingActor.OccupiesSpace as Mobile;
			var zoneLocomotor = arrivingMobile?.Locomotor;

			// classic RA2 hardcodes SpeedType = Track (1) when calling Nearby_Location.
			var trackLocomotor = world.WorldActor?.TraitsImplementing<Locomotor>()
				.FirstOrDefault(l => l.Info.Name == "tracked") ?? zoneLocomotor;

			var pathFinder = world.WorldActor?.TraitOrDefault<IPathFinder>();
			var buildingInfluence = world.WorldActor?.TraitOrDefault<BuildingInfluence>();

			var cx = destCell.X;
			var cy = destCell.Y;
			var layer = destCell.Layer;

			var candidates = new List<CPos>(NearbyLocationMaxCandidates);
			var foundUnoccluded = false;

			void TestCell(int x, int y)
			{
				if (candidates.Count >= NearbyLocationMaxCandidates)
					return;

				var candidate = new CPos(x, y, layer);
				if (!IsClearForNearbyLocation(world, candidate, sourceCell, arrivingActor, trackLocomotor, zoneLocomotor, pathFinder, buildingInfluence, warpingOutActors, claimedDestinations))
					return;

				candidates.Add(candidate);
				if (layer != 0 || !IsOccludedBySouthCliff(map, candidate))
					foundUnoccluded = true;
			}

			for (var r = 0; r < maxRadius; r++)
			{
				for (var dx = -r; dx <= r; dx++)
				{
					TestCell(cx + dx, cy - r);
					if (candidates.Count >= NearbyLocationMaxCandidates)
						break;

					TestCell(cx + dx, cy + r);
					if (candidates.Count >= NearbyLocationMaxCandidates)
						break;
				}

				if (candidates.Count >= NearbyLocationMaxCandidates)
					break;

				for (var dy = -r + 1; dy <= r - 1; dy++)
				{
					TestCell(cx - r, cy + dy);
					if (candidates.Count >= NearbyLocationMaxCandidates)
						break;

					TestCell(cx + r, cy + dy);
					if (candidates.Count >= NearbyLocationMaxCandidates)
						break;
				}

				if (candidates.Count >= NearbyLocationMaxCandidates || foundUnoccluded)
					break;
			}

			if (candidates.Count == 0)
				return null;

			var visible = new List<CPos>(candidates.Count);
			var hidden = new List<CPos>(candidates.Count);
			foreach (var c in candidates)
			{
				if (layer == 0 && IsOccludedBySouthCliff(map, c))
					hidden.Add(c);
				else
					visible.Add(c);
			}

			var tick = (uint)world.WorldTick;
			if (visible.Count > 0)
				return visible[(int)(tick % (uint)visible.Count)];

			return hidden[(int)(tick % (uint)hidden.Count)];
		}

		/// <summary>
		/// Evaluates arrival terrain lethality according to TeleportLocomotionClass:::
		/// - Out of playable map bounds -> Kill.
		/// - Land vehicle on Water (not Naval, not Infantry, not on Bridge) -> Drown.
		/// Naval unit on Bridge or Road -> Kill (or Drown on shore/water).
		/// - Impassable terrain / Cliff / Rock / Wall (uncrushable) / Ship on Land / Infantry on Water ->
		///   Drown if water/shore and not Infantry, else Kill.
		/// </summary>
		public static Ra2ChronoshiftArrivalOutcome EvaluateArrival(
			World world,
			Actor arrivingActor,
			CPos finalDestCell,
			bool isNaval,
			bool drowns)
		{
			var map = world.Map;
			if (!map.ContainsPlayableCell(finalDestCell))
				return Ra2ChronoshiftArrivalOutcome.Kill;

			if (arrivingActor.OccupiesSpace is not Mobile mobile)
				return Ra2ChronoshiftArrivalOutcome.Survive;

			var isInfantry = mobile.Info.LocomotorInfo.SharesCell;
			var terrainType = GetCellTerrainType(world, finalDestCell);
			var isBridge = finalDestCell.Layer == CustomMovementLayerType.ElevatedBridge || terrainType == "Bridge";

			// Classic RA2: Naval=yes units cannot land on a Bridge or Road.
			var navalBridgeOrRoadBlock = isNaval && (isBridge || terrainType == "Road");

			// Classic RA2: Non-naval non-infantry landing on Water (not Bridge/Road) -> Sink/Drown.
			if (terrainType == "Water" && !isNaval && !isInfantry && !isBridge && terrainType != "Road")
				return drowns ? Ra2ChronoshiftArrivalOutcome.Drown : Ra2ChronoshiftArrivalOutcome.Kill;

			// Classic RA2: General passability check (Cliff, Rock, Impassable, Ship on Land, Infantry on Water, uncrushable Wall).
			var terrainUnreachable = mobile.Locomotor.MovementCostForCell(finalDestCell) == PathGraph.MovementCostForUnreachableCell;
			var blockedByUncrushableWall = HasUncrushableWall(world, finalDestCell, arrivingActor, mobile);

			if (navalBridgeOrRoadBlock || terrainUnreachable || blockedByUncrushableWall)
			{
				// Classic RA2: CellClass::Is_Water_Or_Shore_Or_Waterfall && !Infantry -> Sink, else C4Warhead instant kill.
				if (!isInfantry && (terrainType == "Water" || terrainType == "Beach"))
					return drowns ? Ra2ChronoshiftArrivalOutcome.Drown : Ra2ChronoshiftArrivalOutcome.Kill;

				return Ra2ChronoshiftArrivalOutcome.Kill;
			}

			return Ra2ChronoshiftArrivalOutcome.Survive;
		}

		static bool IsClearForNearbyLocation(
			World world,
			CPos candidate,
			CPos sourceCell,
			Actor arrivingActor,
			Locomotor trackLocomotor,
			Locomotor zoneLocomotor,
			IPathFinder pathFinder,
			BuildingInfluence buildingInfluence,
			IReadOnlySet<Actor> warpingOutActors,
			IReadOnlySet<CPos> claimedDestinations)
		{
			if (!world.Map.ContainsPlayableCell(candidate))
				return false;

			if (claimedDestinations != null && claimedDestinations.Contains(candidate))
				return false;

			// CellClass::IsClearToMove checks OccupationFlags == 0 (completely unoccupied).
			foreach (var a in world.ActorMap.GetActorsAt(candidate))
			{
				if (a == null || a == arrivingActor || a.IsDead || a.Disposed)
					continue;

				if (warpingOutActors != null && warpingOutActors.Contains(a))
					continue;

				if (a.OccupiesSpace is Aircraft)
					continue;

				return false;
			}

			if (candidate.Layer == 0 && buildingInfluence != null)
			{
				foreach (var b in buildingInfluence.GetBuildingsAt(candidate))
					if (b != null && !b.IsDead && !b.Disposed)
						return false;
			}

			// SpeedType = Track terrain speed > 0.
			if (trackLocomotor != null && trackLocomotor.MovementCostForCell(candidate) == PathGraph.MovementCostForUnreachableCell)
				return false;

			// Zone match against sourceCell (Get_Zone(srcCell, mappedZone) == Get_Zone(candidate, mappedZone)).
			if (pathFinder != null && zoneLocomotor != null && world.Map.ContainsPlayableCell(sourceCell))
			{
				if (!pathFinder.PathExistsForLocomotor(zoneLocomotor, sourceCell, candidate))
					return false;
			}

			return true;
		}

		static bool HasUncrushableWall(World world, CPos cell, Actor arrivingActor, Mobile arrivingMobile)
		{
			if (!world.Map.Contains(cell))
				return false;

			foreach (var a in world.ActorMap.GetActorsAt(cell))
			{
				if (a == null || a.IsDead || a.Disposed || !IsWallActor(a))
					continue;

				var crushables = a.TraitsImplementing<ICrushable>();
				var canCrush = false;
				foreach (var c in crushables)
				{
					if (c.CrushableBy(a, arrivingActor, arrivingMobile.Locomotor.Info.Crushes))
					{
						canCrush = true;
						break;
					}
				}

				if (!canCrush)
					return true;
			}

			return false;
		}

		static bool IsWallActor(Actor actor)
		{
			return actor.Info.HasTraitInfo<LineBuildNodeInfo>();
		}

		static bool IsAirborne(World world, Actor actor)
		{
			if (actor.IsConditionActive("parachute"))
				return true;

			if (!world.Map.Contains(actor.Location))
				return false;

			return world.Map.DistanceAboveTerrain(actor.CenterPosition).Length > 0;
		}

		static bool HasActiveElevatedBridge(World world, CPos groundCell)
		{
			var customLayers = world.GetCustomMovementLayers();
			if (customLayers == null || customLayers.Length <= CustomMovementLayerType.ElevatedBridge)
				return false;

			var bridgeLayer = customLayers[CustomMovementLayerType.ElevatedBridge];
			if (bridgeLayer == null)
				return false;

			var terrainIndex = bridgeLayer.GetTerrainIndex(groundCell);
			var terrainInfo = world.Map.Rules?.TerrainInfo;
			if (terrainInfo == null || terrainIndex >= terrainInfo.TerrainTypes.Length)
				return false;

			return terrainInfo.TerrainTypes[terrainIndex].Type != "Impassable";
		}

		static string GetCellTerrainType(World world, CPos cell)
		{
			var map = world.Map;
			if (cell.Layer != 0)
			{
				var customLayers = world.GetCustomMovementLayers();
				if (customLayers != null && cell.Layer < customLayers.Length && customLayers[cell.Layer] != null)
				{
					var idx = customLayers[cell.Layer].GetTerrainIndex(cell);
					if (map.Rules?.TerrainInfo != null && idx < map.Rules.TerrainInfo.TerrainTypes.Length)
						return map.Rules.TerrainInfo.TerrainTypes[idx].Type;
				}
			}

			return map.GetTerrainInfo(cell).Type;
		}

		/// <summary>
		/// Approximates RA2's TacticalClass::CoordsToCell screen-raycast occlusion check
		/// used by MapClass::Nearby_Location to prefer cells not hidden behind a taller south cliff.
		/// </summary>
		static bool IsOccludedBySouthCliff(Map map, CPos cell)
		{
			if (map.Grid.Type != MapGridType.RectangularIsometric || map.Grid.MaximumTerrainHeight == 0)
				return false;

			var cellHeight = map.Height[cell];
			for (var k = 1; k <= 4; k++)
			{
				var south = new CPos(cell.X + k, cell.Y + k, 0);
				if (!map.Contains(south))
					continue;

				if (map.Height[south] >= cellHeight + 2 * k)
					return true;
			}

			return false;
		}
	}
}
