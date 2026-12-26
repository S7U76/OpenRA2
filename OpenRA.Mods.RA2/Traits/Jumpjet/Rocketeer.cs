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
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Activities;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.FileFormats;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public sealed class RocketeerProductionTargetInit : ValueActorInit<WPos>, ISingleInstanceInit
	{
		public RocketeerProductionTargetInit() : base(default(WPos)) { }
		public RocketeerProductionTargetInit(WPos value) : base(value) { }
	}

	public class RocketeerInfo : PausableConditionalTraitInfo, IPositionableInfo, IFacingInfo, IMoveInfo, ICruiseAltitudeInfo
	{
		[VoiceReference] public readonly string Voice = "Move";
		[GrantedConditionReference] public readonly string AirborneCondition = "airborne";
		[GrantedConditionReference] public readonly string AirTargetCondition = "air-target";
		public readonly Color TargetLineColor = Color.Green;
		public readonly int JumpjetTurnRate = 4;
		public readonly int JumpjetSpeed = 30;
		public readonly float JumpjetClimb = 20f;
		public readonly float JumpjetCrash = 25f;
		public readonly int JumpjetHeight = 500;
		public readonly float JumpjetAccel = 2f;
		public readonly float JumpjetWobbles = 0.01f;
		public readonly int JumpjetDeviation = 1;
		public readonly bool JumpjetNoWobbles = true;
		public readonly bool BalloonHover = true;
		public WAngle GetInitialFacing() { return new WAngle(640); }
		public WDist GetCruiseAltitude() { return new WDist(JumpjetHeight * 724 / 104); }
		public Color GetTargetLineColor() { return TargetLineColor; }
		public override object Create(ActorInitializer init) { return new Rocketeer(init, this); }
		public bool SharesCell => false;
		public IReadOnlyDictionary<CPos, SubCell> OccupiedCells(ActorInfo info, CPos location, SubCell subCell = SubCell.Any)
		{
			return new Dictionary<CPos, SubCell>();
		}
		public bool CanEnterCell(World world, Actor self, CPos cell, SubCell subCell = SubCell.FullCell,
			Actor ignoreActor = null, BlockedByActor check = BlockedByActor.All) { return world.Map.Contains(cell); }

		Dictionary<string, int> buildingHeights;
		internal int BuildingHeight(string actor)
		{
			if (buildingHeights == null)
			{
				var fs = Game.ModData.DefaultFileSystem;
				var art = new IniFile(fs.Open("art.ini"));
				var rules = new IniFile(fs.Open("rules.ini"));
				buildingHeights = new Dictionary<string, int>();
				foreach (var entry in rules.GetSection("BuildingTypes"))
				{
					var section = rules.GetSection(entry.Value, true);
					var image = section.GetValue("Image", section.Name);
					buildingHeights[section.Name.ToLowerInvariant()] = (int)(double.Parse(art.GetSection(image, true).GetValue("Height", "0"), CultureInfo.InvariantCulture) * 104);
				}
			}
			return buildingHeights.TryGetValue(actor, out var value) ? value : -1;
		}
	}

	// OpenRA supplies orders, map queries and rendering; all flight arithmetic runs in the original RA2 units.
	public sealed class Rocketeer : PausableConditionalTrait<RocketeerInfo>, ITick, ISync, IPositionable, IFacing,
		IMove, IIssueOrder, IResolveOrder, IOrderVoice, ICreationActivity, INotifyAddedToWorld, INotifyRemovedFromWorld,
		IDeathActorInitModifier, IJumpjetWorld, IOverrideAttackMove
	{
		readonly Actor self;
		readonly int cellOffsetY;
		static readonly ConditionalWeakTable<World, Dictionary<CPos, Actor>> Reservations = new();
		readonly Dictionary<CPos, Actor> reservations;
		readonly JumpjetBridgeMap bridgeMap;
		readonly JumpjetTerrainCache terrainCache;
		readonly ICustomMovementLayer elevatedBridgeLayer;
		readonly ElevatedBridgeLayer elevatedBridge;
		readonly bool hasNonStandardElevatedLayer;
		readonly WPos? exit;
		INotifyMoving[] notifyMoving = Array.Empty<INotifyMoving>();
		INotifyCenterPositionChanged[] notifyPosition = Array.Empty<INotifyCenterPositionChanged>();
		RocketeerAirTracker airTracker;
		RocketeerMoveSound moveSound;
		internal int AirBucketIndex = -1;
		int airborneToken = Actor.InvalidConditionToken;
		int airTargetToken = Actor.InvalidConditionToken;
		CPos? claimedCell;
		MovementType movementTypes;
		int cachedFloorX = int.MinValue;
		int cachedFloorY = int.MinValue;
		int cachedFloorHeight;
		CPos cachedCellZCell = new(int.MinValue, int.MinValue);
		int cachedCellZHeight;
		[Sync] int movementHash;
		[Sync] int attackFacing = -1;
		public readonly JumpjetLocomotion Motion;
		internal JumpjetPosition HostPosition => HostCoordinates(Motion.Position);
		internal JumpjetPosition NativeCoordinates(JumpjetPosition p) { return new JumpjetPosition(p.X + 256, p.Y + cellOffsetY, p.Z); }
		JumpjetPosition HostCoordinates(JumpjetPosition p) { return new JumpjetPosition(p.X - 256, p.Y - cellOffsetY, p.Z); }
		internal WPos WorldPosition(JumpjetPosition p) { return ToWorld(HostCoordinates(p)); }
		internal int NativeFrame => RocketeerTiming.Frame(self.World);
		internal bool IsNativeStep => RocketeerTiming.IsStep(self.World);
		public WPos CenterPosition { get; private set; }
		public CPos TopLeft => Cell(Motion.Position);
		public WAngle TurnSpeed => new WAngle(Motion.TurnRate * 4);
		public WAngle Facing
		{
			get { return Ra2MathTables.FromRa2Facing16(attackFacing >= 0 ? attackFacing : Motion.Facing.Current(NativeFrame)); }
			set { attackFacing = -1; Motion.Facing.SetCurrent(Ra2MathTables.ToRa2Facing16(value), NativeFrame); }
		}
		public WRot Orientation => WRot.FromYaw(Facing);
		public bool IsAirborne => Motion.Position.Z > ((IJumpjetWorld)this).FloorHeight(Motion.Position);
		public bool IsAirTarget => Motion.Position.Z - ((IJumpjetWorld)this).FloorHeight(Motion.Position) >= 208;
		public Rocketeer(ActorInitializer init, RocketeerInfo info) : base(info)
		{
			self = init.Self;
			// Like RocketeerHouseData: RA2 cells start at (1, MapSize.X), while OpenRA's isometric Y may be negative.
			cellOffsetY = self.World.Map.MapSize.X * 256;
			reservations = Reservations.GetValue(self.World, _ => new Dictionary<CPos, Actor>());
			bridgeMap = JumpjetBridgeMap.For(self.World);
			terrainCache = JumpjetTerrainCache.For(self.World);
			var customLayers = self.World.GetCustomMovementLayers();
			elevatedBridgeLayer = customLayers != null && customLayers.Length > CustomMovementLayerType.ElevatedBridge
				? customLayers[CustomMovementLayerType.ElevatedBridge]
				: null;
			elevatedBridge = elevatedBridgeLayer as ElevatedBridgeLayer;
			hasNonStandardElevatedLayer = elevatedBridgeLayer != null && elevatedBridge == null;
			var location = init.GetOrDefault<LocationInit>();
			var position = init.GetOrDefault<CenterPositionInit>();
			CenterPosition = position?.Value ?? self.World.Map.CenterOfCell(location?.Value ?? CPos.Zero);
			if (location != null && position != null)
				exit = init.GetOrDefault<RocketeerProductionTargetInit>()?.Value ?? self.World.Map.CenterOfCell(location.Value);
			var facing = init.GetValue<FacingInit, WAngle>(info.GetInitialFacing());
			var original = NativeCoordinates(FromWorld(CenterPosition));
			var floor = (CenterPosition.Z - self.World.Map.DistanceAboveTerrain(CenterPosition).Length) * 104 / 724;
			var safeWobbles = info.JumpjetWobbles <= 0f ? 0.01f : info.JumpjetWobbles;
			Motion = new JumpjetLocomotion(
				original,
				Ra2MathTables.ToRa2Facing16(facing),
				turnRate: info.JumpjetTurnRate,
				speed: info.JumpjetSpeed,
				climb: info.JumpjetClimb,
				crash: info.JumpjetCrash,
				height: info.JumpjetHeight,
				acceleration: info.JumpjetAccel,
				wobbles: safeWobbles,
				deviation: info.JumpjetDeviation,
				noWobbles: info.JumpjetNoWobbles,
				balloonHover: info.BalloonHover,
				groundHeight: floor);
		}
		// 256 leptons per diamond cell; 104 leptons per terrain level. OpenRA uses 724 for each axis/level.
		public static WPos ToWorld(JumpjetPosition p)
		{
			return new WPos(724 + (int)((long)(p.X - p.Y) * 724 / 256),
				(int)((long)(p.X + p.Y) * 724 / 256), (int)((long)p.Z * 724 / 104));
		}
		public static JumpjetPosition FromWorld(WPos p)
		{
			return new JumpjetPosition((int)((long)(p.X - 724 + p.Y) * 256 / 1448),
				(int)((long)(p.Y - p.X + 724) * 256 / 1448), (int)((long)p.Z * 104 / 724));
		}
		internal CPos Cell(JumpjetPosition p) { return new CPos(p.X / 256 - 1, p.Y / 256 - self.World.Map.MapSize.X); }
		internal static CPos HostCell(World world, JumpjetPosition p)
		{
			return new CPos((p.X + 256) / 256 - 1, (p.Y + world.Map.MapSize.X * 256) / 256 - world.Map.MapSize.X);
		}
		JumpjetPosition CellCenter(CPos cell)
		{
			var p = NativeCoordinates(new JumpjetPosition(cell.X * 256 + 128, cell.Y * 256 + 128, 0));
			return new JumpjetPosition(p.X, p.Y, ((IJumpjetWorld)this).FloorHeight(p));
		}
		public bool DestinationOccupied(CPos cell)
		{
			return reservations.TryGetValue(cell, out var actor) && actor != self && !actor.IsDead;
		}
		public bool AtDestination => Motion.State == JumpjetState.Hovering && Motion.Speed == 0
			&& Motion.Position.X == Motion.Destination.X && Motion.Position.Y == Motion.Destination.Y;
		// InfantryClass::GetFireError: arrival-cell scattering does not prevent slow-speed fire.
		internal bool CanFire => Motion.Speed / Motion.MaximumSpeed <= .1;
		public bool MoveTo(WPos position)
		{
			var raw = NativeCoordinates(FromWorld(position));
			var selected = SelectDestination(raw);
			Motion.SetUnresolvedDestination(raw);
			if (!selected.HasValue) return false;
			Motion.MoveTo(selected.Value);
			return true;
		}
		JumpjetPosition? SelectDestination(JumpjetPosition point)
		{
			var map = self.World.Map;
			int Level(JumpjetPosition p) { return map.Height[map.Clamp(Cell(p))]; }
			bool Preferred(JumpjetPosition p)
			{
				return JumpjetCellPosition.ProjectedCell(p, Level, ((IJumpjetWorld)this).IsBridge,
					(JumpjetBridgeMap.For(self.World).Flags(Cell(p)) & 0x1000) != 0).SameCell(p);
			}
			var nearby = JumpjetCellPosition.Nearby(point, NativeFrame, map.MapSize.X + map.MapSize.Y,
				p => TerrainAllowsDestination(self.World, Cell(p)) && DestinationMask(self.World, self, Cell(p)) == 0, Preferred);
			if (!nearby.HasValue) return null;
			var selected = JumpjetCellPosition.Select(nearby.Value, 0, self.World.SharedRandom.Next).Value;
			var floor = ((IJumpjetWorld)this).FloorHeight(selected);
			return new JumpjetPosition(selected.X, selected.Y, floor + (((IJumpjetWorld)this).IsBridge(selected) ? 416 : 0));
		}
		internal static int DestinationMask(World world, Actor self, CPos cell)
		{
			var mask = 0;
			var bridge = (JumpjetBridgeMap.For(world).Flags(cell) & 0x100) != 0;
			foreach (var actor in world.ActorMap.GetActorsAt(cell))
			{
				if (actor == self || actor.IsDead) continue;
				if (bridge && actor.CenterPosition.Z < world.Map.CenterOfCell(cell).Z + 4 * 724) continue;
				if (actor.Info.HasTraitInfo<BuildingInfo>()) { mask |= 0x40; continue; }
				if (actor.OccupiesSpace is not Mobile mobile) continue;
				if (!((IOccupySpaceInfo)mobile.Info).SharesCell) { mask |= 0x20; continue; }
				var p = FromWorld(actor.CenterPosition);
				var slot = 1 + ((p.X & 255) > 128 ? 1 : 0) + ((p.Y & 255) > 128 ? 2 : 0);
				mask |= 1 << slot;
			}
			return mask;
		}
		internal static bool CanSelectDestination(World world, Actor self, CPos cell)
		{
			if (!TerrainAllowsDestination(world, cell)) return false;
			var mask = DestinationMask(world, self, cell);
			return (mask & 0x60) == 0 && (mask & 0x1c) != 0x1c;
		}
		static bool TerrainAllowsDestination(World world, CPos cell)
		{
			if (!world.Map.Contains(cell)) return false;
			if ((JumpjetBridgeMap.For(world).Flags(cell) & 0x100) != 0) return true;
			var terrain = world.Map.GetTerrainInfo(cell).Type;
			// Original Rock/Wall Hover=0 rejects stopping cells without restricting overflight.
			return terrain != "Cliff" && terrain != "Impassable";
		}
		public void Stop()
		{
			self.TraitOrDefault<RocketeerAttack>()?.LeaveAttackMission();
			MoveTo(WorldPosition(CellCenter(self.World.Map.Clamp(TopLeft))));
		}
		public void FaceTarget(WPos position)
		{
			// Firing_AI sets the body facing immediately, independently of the locomotor.
			attackFacing = JumpjetLocomotion.Direction(Motion.Position, NativeCoordinates(FromWorld(position)));
		}
		internal void ClearAim() { attackFacing = -1; }
		protected override void Created(Actor actor)
		{
			notifyMoving = actor.TraitsImplementing<INotifyMoving>().ToArray();
			notifyPosition = actor.TraitsImplementing<INotifyCenterPositionChanged>().ToArray();
			moveSound = actor.TraitOrDefault<RocketeerMoveSound>();
			base.Created(actor);
		}
		void ITick.Tick(Actor actor)
		{
			if (IsTraitDisabled || IsTraitPaused || !IsNativeStep) return;
			var frame = NativeFrame;
			var old = Motion.Position;
			var oldState = Motion.State;
			var wasAirTarget = airTargetToken != Actor.InvalidConditionToken;
			var oldFacingRaw = attackFacing >= 0 ? attackFacing : Motion.Facing.Current(frame);
			Motion.Tick(frame, this);
			var pos = Motion.Position;
			var xyChanged = pos.X != old.X || pos.Y != old.Y;
			var zChanged = pos.Z != old.Z;
			var state = Motion.State;
			var stateChanged = state != oldState;
			if (xyChanged || zChanged || stateChanged || actor.IsDead)
				UpdatePosition(xyChanged, stateChanged, wasAirTarget);
			if (moveSound != null && state != JumpjetState.Grounded && state != JumpjetState.Hovering)
				moveSound.Activate(actor);
			var newFacingRaw = attackFacing >= 0 ? attackFacing : Motion.Facing.Current(frame);
			var turned = oldFacingRaw != newFacingRaw && Ra2MathTables.FromRa2Facing16(oldFacingRaw) != Ra2MathTables.FromRa2Facing16(newFacingRaw);
			var nextMovementTypes = (xyChanged ? MovementType.Horizontal : MovementType.None)
				| (zChanged ? MovementType.Vertical : MovementType.None)
				| (turned ? MovementType.Turn : MovementType.None);
			if (nextMovementTypes != movementTypes)
				CurrentMovementTypes = nextMovementTypes;
			movementHash = Motion.Hash ^ (claimedCell?.GetHashCode() ?? 0);
		}
		void UpdatePosition(bool xyChanged = true, bool stateChanged = true, bool wasAirTarget = false)
		{
			CenterPosition = WorldPosition(Motion.Position);
			if (!self.IsInWorld) return;
			if (xyChanged)
				self.World.UpdateMaps(self, this);
			else
				self.World.ScreenMap.AddOrUpdate(self);
			var floor = ((IJumpjetWorld)this).FloorHeight(Motion.Position);
			var heightAboveFloor = Motion.Position.Z - floor;
			var isAirborne = heightAboveFloor > 0;
			var isAirTarget = heightAboveFloor >= 208;
			if (isAirborne && airborneToken == Actor.InvalidConditionToken && Info.AirborneCondition != null)
				airborneToken = self.GrantCondition(Info.AirborneCondition);
			else if (!isAirborne && airborneToken != Actor.InvalidConditionToken)
				airborneToken = self.RevokeCondition(airborneToken);
			// FootClass::IsInAir uses two 104-lepton levels for weapon eligibility.
			if (isAirTarget && airTargetToken == Actor.InvalidConditionToken && Info.AirTargetCondition != null)
				airTargetToken = self.GrantCondition(Info.AirTargetCondition);
			else if (!isAirTarget && airTargetToken != Actor.InvalidConditionToken)
				airTargetToken = self.RevokeCondition(airTargetToken);
			for (var i = 0; i < notifyPosition.Length; i++)
				notifyPosition[i].CenterPositionChanged(self, 0, 0);
			if (airTracker != null && (xyChanged || stateChanged || !wasAirTarget || !isAirTarget || self.IsDead))
				airTracker.Update(self, this, heightAboveFloor);
		}
		void INotifyAddedToWorld.AddedToWorld(Actor actor)
		{
			if (actor.World.WorldActor != null) airTracker = RocketeerAirTracker.For(actor.World);
			actor.World.AddToMaps(actor, this);
			UpdatePosition();
		}
		void INotifyRemovedFromWorld.RemovedFromWorld(Actor actor) { ReleaseCell(); AirBucketIndex = -1; actor.World.RemoveFromMaps(actor, this); }
		void IDeathActorInitModifier.ModifyDeathActorInit(Actor actor, TypeDictionary init)
		{
			init.Add(new FacingInit(Facing));
		}
		int IJumpjetWorld.FloorHeight(JumpjetPosition p)
		{
			if (terrainCache.IsFlatZero(self.World))
				return 0;

			if (p.X == cachedFloorX && p.Y == cachedFloorY)
				return cachedFloorHeight;

			var map = self.World.Map;
			var world = WorldPosition(p);
			var floor = (world.Z - map.DistanceAboveTerrain(world).Length) * 104 / 724;
			cachedFloorX = p.X;
			cachedFloorY = p.Y;
			cachedFloorHeight = floor;
			return floor;
		}
		int IJumpjetWorld.ObstacleHeight(JumpjetPosition p)
		{
			var cell = Cell(p);
			int height;
			if (terrainCache.IsFlatZero(self.World))
				height = 0;
			else if (cell == cachedCellZCell)
				height = cachedCellZHeight;
			else
			{
				height = self.World.Map.CenterOfCell(cell).Z * 104 / 724;
				cachedCellZCell = cell;
				cachedCellZHeight = height;
			}

			var hasGroundObject = false;
			foreach (var actor in self.World.ActorMap.GetActorsAt(cell))
			{
				if (actor.IsDead)
					continue;

				if (actor.OccupiesSpace is Mobile)
				{
					if (actor != self)
						hasGroundObject = true;
					continue;
				}

				if (actor.Info.HasTraitInfo<BuildingInfo>())
				{
					var building = Info.BuildingHeight(actor.Info.Name);
					if (building >= 0)
						return height + building;
					if (actor != self)
						hasGroundObject = true;
				}
			}

			// CellClass::GetHeight adds 85 leptons for a ground object.
			return height + (hasGroundObject ? 85 : 0);
		}

		bool IJumpjetWorld.IsBridge(JumpjetPosition p)
		{
			var hasElevated = elevatedBridge != null ? elevatedBridge.IsEnabled : hasNonStandardElevatedLayer;
			if (!bridgeMap.HasBridges && !hasElevated)
				return false;

			var cell = Cell(p);
			if ((bridgeMap.Flags(cell) & 0x100) != 0)
				return true;
			return hasElevated && elevatedBridgeLayer.CenterOfCell(cell).Z != 0;
		}
		bool IJumpjetWorld.CellOccupied(JumpjetPosition p) { return DestinationOccupied(Cell(p)); }
		void IJumpjetWorld.OccupyCell(JumpjetPosition p)
		{
			ReleaseCell();
			claimedCell = Cell(p);
			reservations[claimedCell.Value] = self;
		}
		void ReleaseCell()
		{
			if (claimedCell.HasValue && reservations.TryGetValue(claimedCell.Value, out var actor) && actor == self)
				reservations.Remove(claimedCell.Value);
			claimedCell = null;
		}
		void IJumpjetWorld.ReleaseCell() { ReleaseCell(); }
		JumpjetPosition IJumpjetWorld.Scatter(JumpjetPosition p)
		{
			var adjacent = JumpjetLocomotion.AdjacentCell(p, self.World.SharedRandom.Next(8));
			var next = CellCenter(self.World.Map.Clamp(Cell(adjacent)));
			return SelectDestination(next) ?? next;
		}
		public MovementType CurrentMovementTypes
		{
			get { return movementTypes; }
			set { if (movementTypes == value) return; movementTypes = value; foreach (var n in notifyMoving) n.MovementTypeChanged(self, value); }
		}
		public (CPos Cell, SubCell SubCell)[] OccupiedCells() { return Array.Empty<(CPos, SubCell)>(); }
		public bool CanExistInCell(CPos cell) { return self.World.Map.Contains(cell); }
		public bool CanEnterCell(CPos cell, Actor ignoreActor = null, BlockedByActor check = BlockedByActor.All) { return CanExistInCell(cell); }
		public bool IsLeavingCell(CPos cell, SubCell subCell = SubCell.Any) { return false; }
		public SubCell GetValidSubCell(SubCell preferred = SubCell.Any) { return SubCell.Invalid; }
		public SubCell GetAvailableSubCell(CPos cell, SubCell preferredSubCell = SubCell.Any, Actor ignoreActor = null, BlockedByActor check = BlockedByActor.All) { return SubCell.Invalid; }
		public void SetPosition(Actor actor, CPos cell, SubCell subCell = SubCell.Any)
		{
			Motion.SetPosition(NativeCoordinates(new JumpjetPosition(cell.X * 256 + 128, cell.Y * 256 + 128, Motion.Position.Z))); UpdatePosition();
		}
		public void SetPosition(Actor actor, WPos position) { Motion.SetPosition(NativeCoordinates(FromWorld(position))); UpdatePosition(); }
		public void SetCenterPosition(Actor actor, WPos position) { SetPosition(actor, position); }
		Activity ICreationActivity.GetCreationActivity() { return new RocketeerMove(self, Target.FromPos(exit ?? CenterPosition), spawning: true); }
		internal void PlaceOnBridge()
		{
			if (Motion.State != JumpjetState.Grounded || !((IJumpjetWorld)this).IsBridge(Motion.Position)) return;
			var p = Motion.Position;
			Motion.SetPosition(new JumpjetPosition(p.X, p.Y, ((IJumpjetWorld)this).FloorHeight(p) + 416));
			UpdatePosition();
		}
		public Activity MoveTo(CPos cell, int nearEnough = 0, Actor ignoreActor = null, bool evaluateNearestMovableCell = false, Color? targetLineColor = null)
		{
			return new RocketeerMove(self, Target.FromCell(self.World, cell), color: targetLineColor);
		}
		public Activity MoveWithinRange(in Target target, WDist range, WPos? initialTargetPosition = null, Color? targetLineColor = null)
		{
			return MoveWithinRange(target, WDist.Zero, range, initialTargetPosition, targetLineColor);
		}
		public Activity MoveWithinRange(in Target target, WDist minRange, WDist maxRange, WPos? initialTargetPosition = null, Color? targetLineColor = null)
		{
			return new RocketeerMove(self, target, minRange, maxRange, initialTargetPosition, targetLineColor);
		}
		public Activity MoveFollow(Actor actor, in Target target, WDist minRange, WDist maxRange, WPos? initialTargetPosition = null, Color? targetLineColor = null)
		{
			return new RocketeerMove(actor, target, minRange, maxRange, initialTargetPosition, targetLineColor, true);
		}
		public Activity MoveToTarget(Actor actor, in Target target, WPos? initialTargetPosition = null, Color? targetLineColor = null)
		{
			return new RocketeerMove(actor, target, initial: initialTargetPosition, color: targetLineColor);
		}
		public Activity ReturnToCell(Actor actor) { return MoveTo(TopLeft); }
		public Activity MoveIntoTarget(Actor actor, in Target target) { return MoveToTarget(actor, target); }
		public Activity MoveOntoTarget(Actor actor, in Target target, in WVec offset, WAngle? facing, Color? targetLineColor = null)
		{
			return MoveToTarget(actor, Target.FromPos(target.CenterPosition + offset), targetLineColor: targetLineColor);
		}
		public Activity LocalMove(Actor actor, WPos fromPos, WPos toPos)
		{
			var activity = new CallFunc(() => SetPosition(actor, fromPos)); activity.Queue(new RocketeerMove(actor, Target.FromPos(toPos))); return activity;
		}
		public int EstimatedMoveDuration(Actor actor, WPos fromPos, WPos toPos)
		{
			var a = FromWorld(fromPos); var b = FromWorld(toPos);
			return (int)Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y)) / Motion.MaximumSpeed * 3;
		}
		public CPos NearestMoveableCell(CPos cell) { return self.World.Map.Clamp(cell); }
		public bool CanEnterTargetNow(Actor actor, in Target target) { return true; }
		IEnumerable<IOrderTargeter> IIssueOrder.Orders { get { if (!IsTraitDisabled) yield return new MoveTargeter(this); } }
		Order IIssueOrder.IssueOrder(Actor actor, IOrderTargeter order, in Target target, bool queued)
		{
			return order.OrderID == "Move" ? new Order("Move", actor, target, queued) : null;
		}
		void IResolveOrder.ResolveOrder(Actor actor, Order order)
		{
			if (order.OrderString == "Stop") { actor.CancelActivity(); Stop(); }
			else if (order.OrderString == "Move" && !IsTraitDisabled)
			{
				actor.QueueActivity(order.Queued, MoveTo(actor.World.Map.Clamp(actor.World.Map.CellContaining(order.Target.CenterPosition)), targetLineColor: Info.TargetLineColor));
				actor.ShowTargetLines();
			}
		}
		void IOverrideAttackMove.ResolveAttackMove(Actor actor, Order order, CPos cell, Color targetLineColor)
		{
			Func<Activity> getMove = () => MoveTo(cell, 8, targetLineColor: targetLineColor);
			var assault = order.OrderString == "AssaultMove";
			actor.QueueActivity(order.Queued, actor.TraitOrDefault<RocketeerNativeTargets>() == null
				? new AttackMoveActivity(actor, getMove, assault) : new RocketeerAttackMoveActivity(actor, getMove, assault));
			actor.ShowTargetLines();
		}
		string IOrderVoice.VoicePhraseForOrder(Actor actor, Order order) { return order.OrderString == "Move" ? Info.Voice : null; }
		sealed class MoveTargeter : IOrderTargeter
		{
			readonly Rocketeer movement;
			public MoveTargeter(Rocketeer movement) { this.movement = movement; }
			public string OrderID => "Move";
			public int OrderPriority => 4;
			public bool IsQueued { get; private set; }
			public bool TargetOverridesSelection(Actor actor, in Target target, List<Actor> actors, CPos cell, TargetModifiers modifiers)
			{
				return target.Type == TargetType.Actor && (target.Actor.Owner != actor.Owner || actor.World.Selection.Contains(target.Actor)) || modifiers.HasModifier(TargetModifiers.ForceMove);
			}
			public bool CanTarget(Actor actor, in Target target, ref TargetModifiers modifiers, ref string cursor)
			{
				if (target.Type != TargetType.Terrain) return false;
				IsQueued = modifiers.HasModifier(TargetModifiers.ForceQueue);
				cursor = movement.IsTraitPaused || !actor.World.Map.Contains(actor.World.Map.CellContaining(target.CenterPosition)) ? "move-blocked" : "move";
				return true;
			}
		}
	}
	sealed class RocketeerRetaliationActivity : Activity
	{
		readonly bool restoreGuard;
		internal RocketeerRetaliationActivity(Activity attack, Activity resume)
		{
			restoreGuard = resume == null;
			QueueChild(attack);
			if (resume != null) QueueChild(resume);
		}
		internal RocketeerAttackActivity CurrentAttack => ChildActivity?.IsCanceling == false ? ChildActivity as RocketeerAttackActivity : null;
		internal Activity Resume(Actor self)
		{
			return (ChildActivity as RocketeerAttackActivity)?.Resume(self) ?? (ChildActivity as RocketeerMove)?.Resume(self);
		}
		public override bool Tick(Actor self) { return TickChild(self); }
		protected override void OnLastRun(Actor self) { if (!IsCanceling && restoreGuard) self.Trait<RocketeerAttack>().OverrideMission(5); }
		public override IEnumerable<Target> GetTargets(Actor self) { return ChildActivity?.GetTargets(self) ?? Target.None; }
		public override bool TargetsActor(Actor self, Actor target) { return ChildActivity != null && ChildActivity.TargetsActor(self, target); }
		public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self) { return ChildActivity?.TargetLineNodes(self) ?? Enumerable.Empty<TargetLineNode>(); }
	}
	sealed class RocketeerAttackMoveActivity : AttackMoveActivity
	{
		readonly Func<Activity> getMove;
		readonly Rocketeer movement;
		readonly RocketeerAttack attackTrait;
		readonly RocketeerNativeTargets targets;
		bool moving;
		internal RocketeerAttackActivity CurrentAttack => ChildActivity?.IsCanceling == false
			? ChildActivity as RocketeerAttackActivity ?? (ChildActivity as RocketeerRetaliationActivity)?.CurrentAttack : null;
		public override Target CurrentAttackTarget => CurrentAttack?.CurrentTarget ?? Target.Invalid;
		internal RocketeerAttackMoveActivity(Actor self, Func<Activity> getMove, bool assault) : base(self, getMove, assault)
		{
			this.getMove = getMove;
			movement = self.Trait<Rocketeer>(); attackTrait = self.Trait<RocketeerAttack>(); targets = self.Trait<RocketeerNativeTargets>();
		}
		internal void Retaliate(Actor self, in Target target, bool damage = false)
		{
			var resume = damage ? CurrentAttack?.Resume(self) : null;
			moving = false; ChildActivity?.Cancel(self);
			var attack = attackTrait.GetAttackActivity(self, AttackSource.AttackMove, target, true, false);
			QueueChild(resume == null ? attack : new RocketeerRetaliationActivity(attack, resume));
		}
		public override bool Tick(Actor self)
		{
			if (IsCanceling) return TickChild(self);
			if (!movement.IsNativeStep) return false;
			// Foot runs behind the same 0x148 targeting timer as Guard, preserving the navigation target.
			if (ChildActivity == null || moving)
			{
				attackTrait.PollMove(movement.NativeFrame, self.World.SharedRandom);
				var target = targets.Poll(Target.Invalid);
				if (target.IsValidFor(self)) Retaliate(self, target);
				if (ChildActivity == null) { moving = true; QueueChild(getMove()); }
			}
			else if (CurrentAttack is { } active)
			{
				var target = targets.PollAttackMove(active.CurrentTarget);
				if (target.Type == TargetType.Actor && (active.CurrentTarget.Type != TargetType.Actor || target.Actor != active.CurrentTarget.Actor))
					Retaliate(self, target);
				else if (target.Type == TargetType.Invalid)
				{
					moving = true; ChildActivity.Cancel(self); QueueChild(getMove());
				}
			}
			return TickChild(self) && moving;
		}
		public override IEnumerable<Target> GetTargets(Actor self) { return ChildActivity?.GetTargets(self) ?? Target.None; }
		public override bool TargetsActor(Actor self, Actor target) { return ChildActivity != null && ChildActivity.TargetsActor(self, target); }
		public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self) { return getMove().TargetLineNodes(self); }
	}
	sealed class RocketeerMove : Activity
	{
		readonly Rocketeer movement;
		readonly RocketeerAttack attackTrait;
		readonly WDist min, max;
		readonly Color? color;
		readonly bool follow, spawning;
		readonly bool restoring;
		Target target, lastVisible;
		bool started, guardCreation;
		internal Activity Resume(Actor self) { return new RocketeerMove(self, target, min, max, color: color, follow: follow, restoring: true); }
		public RocketeerMove(Actor self, in Target target, WDist min = default, WDist max = default, WPos? initial = null, Color? color = null, bool follow = false, bool spawning = false, bool restoring = false)
		{
			movement = self.Trait<Rocketeer>(); attackTrait = self.TraitOrDefault<RocketeerAttack>(); this.target = target; this.min = min; this.max = max; this.color = color; this.follow = follow; this.spawning = spawning; this.restoring = restoring;
			var type = target.Type;
			if (type != TargetType.Invalid && (type != TargetType.Actor || target.Actor.CanBeViewedByPlayer(self.Owner)))
				lastVisible = Target.FromPos(target.CenterPosition);
			else if (initial.HasValue) lastVisible = Target.FromPos(initial.Value);
		}
		protected override void OnFirstRun(Actor self) { if (restoring) attackTrait?.OverrideMission(2); }
		public override bool Tick(Actor self)
		{
			if (IsCanceling) return true;
			if (!movement.IsNativeStep) return false;
			if (started && !follow && target.Type == TargetType.Terrain && max == WDist.Zero)
			{
				if (movement.AtDestination)
					return true;
				attackTrait?.PollMove(movement.NativeFrame, self.World.SharedRandom);
				return false;
			}
			if (started && movement.AtDestination && !follow) return true;
			target = target.Recalculate(self.Owner, out var hidden);
			var valid = !hidden && target.IsValidFor(self);
			if (valid)
				lastVisible = target.Type == TargetType.Terrain ? target : Target.FromTargetPositions(target);
			else if (!lastVisible.IsValidFor(self))
				return true;
			var current = valid ? target : lastVisible;
			if (max > WDist.Zero && current.IsInRange(self.CenterPosition, max) && !current.IsInRange(self.CenterPosition, min))
			{
				if (started) movement.Stop(); return !follow;
			}
			if (!started || follow && movement.AtDestination)
			{
				if (!started) guardCreation = spawning && current.CenterPosition == self.CenterPosition;
				if (!started && spawning) movement.PlaceOnBridge();
				if (guardCreation) attackTrait?.PollGuard(movement.NativeFrame, self.World.SharedRandom);
				else attackTrait?.PollMove(movement.NativeFrame, self.World.SharedRandom);
				movement.Motion.HasTarget = false;
				if (!movement.MoveTo(current.CenterPosition)) return true;
				started = true; return guardCreation;
			}
			attackTrait?.PollMove(movement.NativeFrame, self.World.SharedRandom);
			return movement.AtDestination && !follow;
		}
		public override IEnumerable<Target> GetTargets(Actor self) { yield return target; }
		public override bool TargetsActor(Actor self, Actor target) { return this.target.Type == TargetType.Actor && this.target.Actor == target; }
		public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self) { if (color.HasValue) yield return new TargetLineNode(target, color.Value); }
	}
}
