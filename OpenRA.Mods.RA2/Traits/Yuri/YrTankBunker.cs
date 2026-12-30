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

using System.Collections.Generic;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Traits.Render;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Yuri's Revenge Tank Bunker: houses a tank inside fortified walls, renders its voxel hull/turret in the pit, and lets it fire its own weapons.")]
	public class YrTankBunkerInfo : YrBattleFortressInfo
	{
		[Desc("Sounds played when the Tank Bunker walls rise around a newly housed tank.")]
		public readonly string[] WallsUpSounds = { "btanupa.wav" };

		[Desc("Sounds played when the Tank Bunker walls lower to release a housed tank.")]
		public readonly string[] WallsDownSounds = { "btandowa.wav" };

		[Desc("Visual ZOffset used when rendering the housed tank inside the bunker pit (between back and front walls).")]
		public readonly int HousedTankZOffset = 128;

		public override object Create(ActorInitializer init) => new YrTankBunker(init.Self, this);
	}

	public class YrTankBunker : YrBattleFortress
	{
		readonly YrTankBunkerInfo bunkerInfo;
		readonly Cargo cargo;
		readonly Ra2VoxelRendererWorld voxelRendererWorld;
		WAngle turretFacing = new(384);
		WAngle bodyFacing = new(384);

		public YrTankBunker(Actor self, YrTankBunkerInfo info)
			: base(self, info)
		{
			bunkerInfo = info;
			cargo = self.Trait<Cargo>();
			voxelRendererWorld = self.World.WorldActor.TraitOrDefault<Ra2VoxelRendererWorld>();
		}

		protected override void OnPassengerEntered(Actor self, Actor passenger)
		{
			base.OnPassengerEntered(self, passenger);

			var facingTrait = passenger.TraitOrDefault<IFacing>();
			if (facingTrait != null)
			{
				bodyFacing = facingTrait.Facing;
				turretFacing = facingTrait.Facing;
			}

			if (bunkerInfo.WallsUpSounds.Length > 0)
				Game.Sound.Play(SoundType.World, bunkerInfo.WallsUpSounds, self.World, self.CenterPosition);
		}

		protected override void OnPassengerExited(Actor self, Actor passenger)
		{
			base.OnPassengerExited(self, passenger);

			if (bunkerInfo.WallsDownSounds.Length > 0)
				Game.Sound.Play(SoundType.World, bunkerInfo.WallsDownSounds, self.World, self.CenterPosition);
		}

		public override void DoAttack(Actor self, in Target target)
		{
			var housed = cargo.Passengers.FirstOrDefault();
			if (housed != null && !housed.Disposed && target.IsValidFor(self))
			{
				housed.TraitOrDefault<IPositionable>()?.SetCenterPosition(housed, self.CenterPosition);

				var targetedPos = GetTargetPosition(self.CenterPosition, target);
				var targetYaw = (targetedPos - self.CenterPosition).Yaw;

				var turrets = housed.TraitsImplementing<Turreted>();
				var anyTurret = false;
				foreach (var t in turrets)
				{
					anyTurret = true;
					t.FaceTarget(housed, target);
					turretFacing = t.WorldOrientation.Yaw;
				}

				if (!anyTurret)
					turretFacing = targetYaw;
			}

			base.DoAttack(self, target);

			// Forward spin-up / firing notifications to housed passenger traits (e.g. Gattling Tank).
			if (housed != null && !housed.Disposed)
			{
				var gattling = housed.TraitOrDefault<YrGattling>();
				if (gattling != null)
				{
					var activeArmament = Armaments.FirstOrDefault(a => a.Actor == housed && !a.IsTraitDisabled);
					if (activeArmament != null)
						((INotifyAttack)gattling).Attacking(housed, target, activeArmament, null);
				}
			}
		}

		protected override void Tick(Actor self)
		{
			base.Tick(self);

			// Keep housed tank armaments (reload/burst timers) and Gattling spin-up ticking while inside Cargo.
			var housed = cargo.Passengers.FirstOrDefault();
			if (housed != null && !housed.Disposed)
			{
				if (!housed.IsInWorld)
				{
					foreach (var arm in Armaments)
					{
						if (arm.Actor == housed && !arm.IsTraitDisabled)
							((IActiveTick)arm).ActiveTick(housed);
					}
				}

				var gattling = housed.TraitOrDefault<YrGattling>();
				if (gattling != null)
					((ITick)gattling).Tick(housed);
			}
		}

		protected override IEnumerable<IRenderable> Render(Actor self, WorldRenderer wr)
		{
			foreach (var r in base.Render(self, wr))
				yield return r;

			if (voxelRendererWorld == null || self.IsDead || cargo.IsEmpty())
				yield break;

			var housed = cargo.Passengers.FirstOrDefault();
			if (housed == null || housed.Disposed)
				yield break;

			var voxelInfo = housed.Info.TraitInfos<WithRa2VoxelUnitInfo>().FirstOrDefault();
			if (voxelInfo == null)
				yield break;

			var bodyName = voxelInfo.ResolveBodyName(housed.Info);
			var paletteName = voxelInfo.IsPlayerPalette ? voxelInfo.Palette + housed.Owner.InternalName : voxelInfo.Palette;
			var palette = wr.Palette(paletteName);
			var pos = self.CenterPosition;

			// Render the housed tank at bunker center with its turret tracking the current target.
			var renderables = WithRa2VoxelUnit.BuildRenderables(
				voxelRendererWorld,
				voxelInfo,
				bodyName,
				voxelInfo.Turret,
				0,
				pos,
				pos,
				0,
				bodyFacing,
				turretFacing,
				0,
				WAngle.Zero,
				WAngle.Zero,
				palette,
				0,
				WAngle.Zero);

			foreach (var r in renderables)
				yield return r.WithZOffset(bunkerInfo.HousedTankZOffset);
		}
	}
}
