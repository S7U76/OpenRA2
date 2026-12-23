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
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public class RocketeerProductionInfo : ProductionInfo
	{
		public override object Create(ActorInitializer init) { return new RocketeerProduction(init, this); }
	}

	public class RocketeerProduction : Production, ITick
	{
		readonly CVec? preferredExit;
		readonly WVec nativeExitOffset;
		int guardClearTicks;
		// BuildingClass::FindExitCell, foundation tables initialized.
		static readonly CVec[] ExitCells =
		{
			new(0, 2), new(1, 2), new(2, 2), new(-1, 2), new(3, 2),
			new(-1, 1), new(3, 1), new(-1, 0), new(3, 0),
			new(0, -1), new(1, -1), new(2, -1), new(-1, -1), new(3, -1)
		};

		static readonly CVec[] SovietExitCells =
		{
			new(0, 2), new(1, 2), new(-1, 2), new(2, 2), new(-1, 1), new(2, 1),
			new(-1, 0), new(2, 0), new(0, -1), new(1, -1), new(-1, -1), new(2, -1)
		};

		// Yuri Barracks (yabrck) 2x3 foundation perimeter, starting at the front door (1, 3).
		static readonly CVec[] YuriExitCells =
		{
			new(1, 3), new(0, 3), new(2, 3), new(-1, 3),
			new(2, 2), new(-1, 2), new(2, 1), new(-1, 1),
			new(2, 0), new(-1, 0),
			new(0, -1), new(1, -1), new(-1, -1), new(2, -1)
		};

		public RocketeerProduction(ActorInitializer init, RocketeerProductionInfo info)
			: base(init, info)
		{
			var native = RocketeerTargetRules.For(Game.ModData).Type(init.Self);
			if (native != null)
			{
				if (RocketeerTargetRules.GetBool(native, "GDIBarracks", false)) preferredExit = new CVec(1, 2);
				else if (RocketeerTargetRules.GetBool(native, "NODBarracks", false)) preferredExit = new CVec(2, 2);
				nativeExitOffset = FieldLoader.GetValue<WVec>("ExitCoord", native.GetValue("ExitCoord", "0,0,0"));
			}
			else if (init.Self.Info.TraitInfoOrDefault<BuildingInfo>()?.Dimensions == new CVec(2, 3))
				preferredExit = new CVec(1, 3);
		}

		static CVec[] PerimeterExitsFor(Actor self)
		{
			var dims = self.Info.TraitInfoOrDefault<BuildingInfo>()?.Dimensions ?? new CVec(2, 2);
			if (dims.X == 2 && dims.Y == 3)
				return YuriExitCells;
			return dims.X == 2 ? SovietExitCells : ExitCells;
		}

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled || IsTraitPaused)
				return;

			if (--guardClearTicks > 0)
				return;

			guardClearTicks = 81 + self.World.SharedRandom.Next(3);
			var doorOffset = preferredExit ?? PerimeterExitsFor(self)[0];
			var doorCell = self.Location + doorOffset;
			if (self.World.ActorMap.GetActorsAt(doorCell).Count(a => a != self && !a.IsDead && a.AppearsFriendlyTo(self) && a.OccupiesSpace is Mobile) >= 3)
				WarFactoryProduction.ClearExit(self, doorCell);
		}

		Exit BuildPerimeterExit(Actor self, CVec offset)
		{
			var dimensions = self.Info.TraitInfoOrDefault<BuildingInfo>()?.Dimensions ?? new CVec(2, 2);
			var inside = new CVec(offset.X.Clamp(0, dimensions.X - 1), offset.Y.Clamp(0, dimensions.Y - 1));
			var spawnPosition = self.World.Map.CenterOfCell(self.Location + inside);
			if (preferredExit == offset && nativeExitOffset != WVec.Zero)
			{
				var native = Rocketeer.FromWorld(spawnPosition);
				spawnPosition = Rocketeer.ToWorld(new JumpjetPosition(
					native.X + nativeExitOffset.X, native.Y + nativeExitOffset.Y, native.Z + nativeExitOffset.Z));
			}

			var spawn = spawnPosition - self.CenterPosition;
			var info = new ExitInfo();
			FieldLoader.LoadField(info, nameof(ExitInfo.SpawnOffset), spawn.ToString());
			FieldLoader.LoadField(info, nameof(ExitInfo.ExitCell), offset.ToString());
			return new Exit(info);
		}

		protected override Exit SelectExit(Actor self, ActorInfo producee, string productionType, Func<Exit, bool> p)
		{
			var exits = PerimeterExitsFor(self);

			if (!producee.HasTraitInfo<RocketeerInfo>())
			{
				var mobileInfo = producee.TraitInfoOrDefault<MobileInfo>();
				if (mobileInfo == null)
					return base.SelectExit(self, producee, productionType, p);

				// Order perimeter exits: towards RallyPoint if set, otherwise preferred door first then clockwise perimeter.
				IEnumerable<CVec> ordered;
				if (Rally != null && Rally.Path.Count > 0)
				{
					var rallyPos = self.World.Map.CenterOfCell(Rally.Path[0]);
					ordered = exits.OrderBy(o => (self.World.Map.CenterOfCell(self.Location + o) - rallyPos).HorizontalLengthSquared);
				}
				else if (preferredExit.HasValue)
				{
					ordered = exits.Prepend(preferredExit.Value).Distinct();
				}
				else
				{
					ordered = exits;
				}

				var orderedList = ordered.ToList();
				foreach (var offset in orderedList)
				{
					var cell = self.Location + offset;
					if (mobileInfo.CanEnterCell(self.World, self, cell, ignoreActor: self))
						return BuildPerimeterExit(self, offset);
				}

				// All perimeter cells are full: scatter friendly units around the primary exit and try once more.
				var clearCell = self.Location + orderedList[0];
				WarFactoryProduction.ClearExit(self, clearCell);
				foreach (var offset in orderedList)
				{
					var cell = self.Location + offset;
					if (mobileInfo.CanEnterCell(self.World, self, cell, ignoreActor: self))
						return BuildPerimeterExit(self, offset);
				}

				return null;
			}

			// FindExitCell tries the barracks door before the foundation ring.
			if (preferredExit.HasValue && Rocketeer.CanSelectDestination(self.World, null, self.Location + preferredExit.Value))
			{
				var preferred = new ExitInfo();
				FieldLoader.LoadField(preferred, nameof(ExitInfo.ExitCell), preferredExit.Value.ToString());
				return new Exit(preferred);
			}
			foreach (var offset in exits)
			{
				var cell = self.Location + offset;
				if (!Rocketeer.CanSelectDestination(self.World, null, cell)) continue;
				var info = new ExitInfo();
				FieldLoader.LoadField(info, nameof(ExitInfo.ExitCell), offset.ToString());
				return new Exit(info);
			}

			return null;
		}

		public override void DoProduction(Actor self, ActorInfo producee, ExitInfo exitinfo, string productionType, TypeDictionary inits)
		{
			if (exitinfo != null && producee.HasTraitInfo<RocketeerInfo>())
			{
				// Infantry factory branch clamps birth inside the foundation.
				var dimensions = self.Info.TraitInfo<BuildingInfo>().Dimensions;
				var inside = new CVec(exitinfo.ExitCell.X.Clamp(0, dimensions.X - 1), exitinfo.ExitCell.Y.Clamp(0, dimensions.Y - 1));
				var spawnPosition = self.World.Map.CenterOfCell(self.Location + inside);
				if (preferredExit == exitinfo.ExitCell)
				{
					// adds ExitCoord only at the native preferred barracks exit.
					var native = Rocketeer.FromWorld(spawnPosition);
					spawnPosition = Rocketeer.ToWorld(new JumpjetPosition(native.X + nativeExitOffset.X,
						native.Y + nativeExitOffset.Y, native.Z + nativeExitOffset.Z));
				}
				var spawn = spawnPosition - self.CenterPosition;
				var exit = new ExitInfo();
				FieldLoader.LoadField(exit, nameof(ExitInfo.SpawnOffset), spawn.ToString());
				FieldLoader.LoadField(exit, nameof(ExitInfo.ExitCell), exitinfo.ExitCell.ToString());
				FieldLoader.LoadField(exit, nameof(ExitInfo.ExitDelay), exitinfo.ExitDelay.ToString());
				var center = new JumpjetPosition(self.Location.X * 256 + dimensions.X * 128, self.Location.Y * 256 + dimensions.Y * 128, 0);
				var outside = new JumpjetPosition((self.Location.X + exitinfo.ExitCell.X) * 256 + 128,
					(self.Location.Y + exitinfo.ExitCell.Y) * 256 + 128, 0);
				var direction = (((JumpjetLocomotion.Direction(center, outside) >> 7) + 1) >> 1) & 255;
				FieldLoader.LoadField(exit, nameof(ExitInfo.Facing), new WAngle((896 - direction * 4) & 1023).ToString());
				exitinfo = exit;
				var specific = new TypeDictionary();
				foreach (var init in inits) specific.Add(init);
				// Unlimbo consumes the archived rally target; ground HoverAttack Guard otherwise selects nearby.
				specific.Add(new RocketeerProductionTargetInit(Rally != null && Rally.Path.Count > 0
					? self.World.Map.CenterOfCell(Rally.Path[0]) : spawnPosition));
				inits = specific;
			}
			else if (exitinfo != null && producee.HasTraitInfo<MobileInfo>())
			{
				// Match RA2 BuildingClass::Mission_Unload 0.5x factory exit speed (same as WarFactoryProduction).
				var specific = new TypeDictionary();
				foreach (var init in inits)
					specific.Add(init);
				specific.Add(new CreationExitSpeedPercentageInit(50));
				inits = specific;
			}

			base.DoProduction(self, producee, exitinfo, productionType, inits);
		}

		protected override void QueueProductionMove(Actor self, Actor newUnit, IMove move, List<CPos> exitLocations)
		{
			if (newUnit.TraitOrDefault<Rocketeer>() == null)
			{
				base.QueueProductionMove(self, newUnit, move, exitLocations);
				return;
			}
			// The creation activity handles the first rally point; native barracks do not force an exit-cell leg.
			for (var i = 1; i < exitLocations.Count; i++)
				newUnit.QueueActivity(move.MoveTo(exitLocations[i], 1, evaluateNearestMovableCell: true));
		}
	}
}
