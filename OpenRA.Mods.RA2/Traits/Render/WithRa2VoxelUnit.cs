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
using OpenRA.Graphics;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Primitives;
using OpenRA.Traits;
using Util = OpenRA.Mods.Common.Util;

namespace OpenRA.Mods.RA2.Traits.Render
{
	[Desc("Renders a unit (vehicle, naval vessel, or aircraft) using Red Alert 2's native CPU voxel rasterizer, voxels.vpl lighting, and 3D ramp/orientation tilting.")]
	public sealed class WithRa2VoxelUnitInfo : ConditionalTraitInfo, IRenderActorPreviewInfo
	{
		[Desc("Skip rendering a hull VXL (for SHP buildings with a native RA2 voxel turret such as yaggun).")]
		public readonly bool SkipBody = false;

		[Desc("Hull VXL/HVA base filename without extension (defaults to actor name).")]
		public readonly string Body = null;

		[Desc("Optional alternate hull VXL/HVA shown while docked/unloading at a refinery (e.g. cmon, horv).")]
		public readonly string DockBody = null;

		[Desc("Optional turret VXL/HVA base filename without extension (e.g. mtnktur).")]
		public readonly string Turret = null;

		[Desc("Optional charge-stage turret VXLs driven by Prism reload timing (e.g. sreftur1, sreftur2, sreftur3).")]
		public readonly string[] ChargeTurrets = null;

		[Desc("Optional barrel VXL/HVA base filename without extension (e.g. mtnkbarl).")]
		public readonly string Barrel = null;

		[Desc("Turreted trait name to track for turret/barrel orientation.")]
		public readonly string TurretName = "primary";

		[Desc("Original RA2 TurretSpins=yes: turret rotates continuously instead of aiming (e.g. Yuri Floating Disc).")]
		public readonly bool TurretSpins = false;

		[Desc("Turret spin speed in WAngle units per 16 ms RA2 frame (1024 = full turn; RA2 advances 8/256 turn per frame = 32). Converted to real time via World.Timestep.")]
		public readonly int TurretSpinRate = 32;

		[Desc("RA2 art.ini TurretOffset in leptons along the hull's local forward axis.")]
		public readonly int TurretOffset = 0;

		[Desc("Optional pivot offset in RA2 leptons along the turret's own forward axis (centers off-origin turret VXLs on their pedestal).")]
		public readonly int TurretPivotOffset = 0;

		[Desc("Animate multi-frame turret HVA (e.g. spinning Gattling barrels) while firing.")]
		public readonly bool AnimateTurretWhileFiring = false;

		[Desc("Tilt the voxel turret upward when aiming at airborne targets (e.g. Yuri Gattling Cannon AA pitch).")]
		public readonly bool AimTurretPitch = false;

		[Desc("3D voxel-space pivot (X, Y, Z) around which turret pitch rotates so elevated turrets tilt cleanly on their pedestal.")]
		public readonly float3 TurretPitchPivot = float3.Zero;

		[Desc("Number of quantized facings on flat ground (32 = stock RA2, 64 = extra smooth).")]
		public readonly int Facings = 64;

		[Desc("Number of quantized facings while tilted on ramps (keeps cache compact).")]
		public readonly int RampFacings = 32;

		[PaletteReference(nameof(IsPlayerPalette))]
		[Desc("Custom palette name.")]
		public readonly string Palette = "player";

		[Desc("Palette is a player palette base name.")]
		public readonly bool IsPlayerPalette = true;

		[Desc("Render native RA2 ground-projected voxel shadow.")]
		public readonly bool ShowShadow = true;

		[Desc("Animate multi-frame HVA (e.g. helicopter rotors) while airborne.")]
		public readonly bool AnimateInAir = false;

		[Desc("Ticks per HVA frame when AnimateInAir is enabled.")]
		public readonly int AnimationTickRate = 1;

		[Desc("Apply actor Pitch and Roll (for banking/pitching aircraft and crashing husks).")]
		public readonly bool UseActorPitchRoll = false;

		[Desc("Render this variant in map editor / actor previews.")]
		public readonly bool Preview = true;

		[Desc("Base ZOffset for painter sorting against nearby actors and effects.")]
		public readonly int ZOffset = 0;

		[Desc("GPU depth-buffer Z offset in screen pixels (matches Offset: 0, 0, 16 on infantry so front infantry never clips behind tanks, expanding automatically when larger hulls/ramps need extra terrain clearance).")]
		public readonly float DepthOffset = 16f;

		[Desc("Optional 2D screen-space pixel offset.")]
		public readonly float2 VisualOffset = float2.Zero;

		[Desc("RA2 1.006 HoverLocomotionClass visual hover cushion & bobbing (period 36t moving / 39t idle).")]
		public readonly bool HoverBob = false;

		public string ResolveBodyName(ActorInfo actorInfo)
		{
			if (SkipBody)
				return null;

			return string.IsNullOrEmpty(Body) ? actorInfo.Name.ToLowerInvariant() : Body;
		}

		public override object Create(ActorInitializer init) => new WithRa2VoxelUnit(init, this);

		public IEnumerable<IActorPreview> RenderPreview(ActorPreviewInitializer init)
		{
			if (!Preview)
				yield break;

			var rendererWorld = init.World.WorldActor.TraitOrDefault<Ra2VoxelRendererWorld>();
			if (rendererWorld == null)
				yield break;

			var ownerName = init.Get<OwnerInit>().InternalName;
			var palette = init.WorldRenderer.Palette(IsPlayerPalette ? Palette + ownerName : Palette);
			var facing = init.GetValue<FacingInit, WAngle>(new WAngle(384));

			var turretFacing = facing;
			var turretInfo = init.Actor.TraitInfos<TurretedInfo>().FirstOrDefault(t => t.Turret == TurretName);
			if (turretInfo != null)
				turretFacing = turretInfo.WorldFacingFromInit(init)();

			var bodyName = ResolveBodyName(init.Actor);
			yield return new Ra2VoxelActorPreview(rendererWorld, this, bodyName, facing, turretFacing, palette);
		}
	}

	sealed class Ra2VoxelActorPreview : IActorPreview
	{
		readonly Ra2VoxelRendererWorld rendererWorld;
		readonly WithRa2VoxelUnitInfo info;
		readonly string bodyName;
		readonly WAngle bodyFacing;
		readonly WAngle turretFacing;
		readonly PaletteReference palette;

		public Ra2VoxelActorPreview(
			Ra2VoxelRendererWorld rendererWorld,
			WithRa2VoxelUnitInfo info,
			string bodyName,
			WAngle bodyFacing,
			WAngle turretFacing,
			PaletteReference palette)
		{
			this.rendererWorld = rendererWorld;
			this.info = info;
			this.bodyName = bodyName;
			this.bodyFacing = bodyFacing;
			this.turretFacing = turretFacing;
			this.palette = palette;
		}

		void IActorPreview.Tick() { }

		IEnumerable<IRenderable> IActorPreview.Render(WorldRenderer wr, WPos pos)
		{
			return WithRa2VoxelUnit.BuildRenderables(
				rendererWorld, info, bodyName, info.Turret, 0, pos, pos, 0, bodyFacing, turretFacing, 0, WAngle.Zero, WAngle.Zero, palette,
				allowHd: false);
		}

		static int2 CenteredUiPos(int2 pos, Sprite sprite, float2 offsetPx, float scale)
		{
			return pos + new int2(
				(int)(scale * (offsetPx.X - sprite.Size.X * 0.5f)),
				(int)(scale * (offsetPx.Y - sprite.Size.Y * 0.5f)));
		}

		IEnumerable<IRenderable> IActorPreview.RenderUI(WorldRenderer wr, int2 pos, float scale)
		{
			var visualOffset = info.VisualOffset;
			var body = string.IsNullOrEmpty(bodyName)
				? null
				: rendererWorld.GetSprite(bodyName, 0, bodyFacing, info.Facings, 0, false, allowHd: false);
			if (body != null && !body.Bounds.IsEmpty)
				yield return new UISpriteRenderable(body, WPos.Zero, CenteredUiPos(pos, body, visualOffset, scale), info.ZOffset, palette, scale);

			if (!string.IsNullOrEmpty(info.Turret) || !string.IsNullOrEmpty(info.Barrel))
			{
				var turretOffsetPx = visualOffset
					+ Ra2VoxelMath.ProjectTurretOffsetPx(info.TurretOffset, bodyFacing, 0)
					+ Ra2VoxelMath.ProjectTurretOffsetPx(info.TurretPivotOffset, turretFacing, 0);
				var barrelOver = Ra2VoxelMath.DrawBarrelOverTurret(turretFacing);
				var turretSprite = !string.IsNullOrEmpty(info.Turret)
					? rendererWorld.GetSprite(info.Turret, 0, turretFacing, info.Facings, 0, false, allowHd: false)
					: null;
				var barrelSprite = !string.IsNullOrEmpty(info.Barrel)
					? rendererWorld.GetSprite(info.Barrel, 0, turretFacing, info.Facings, 0, false, allowHd: false)
					: null;

				if (barrelOver)
				{
					if (turretSprite != null && !turretSprite.Bounds.IsEmpty)
						yield return new UISpriteRenderable(turretSprite, WPos.Zero, CenteredUiPos(pos, turretSprite, turretOffsetPx, scale), info.ZOffset + 1, palette, scale);
					if (barrelSprite != null && !barrelSprite.Bounds.IsEmpty)
						yield return new UISpriteRenderable(barrelSprite, WPos.Zero, CenteredUiPos(pos, barrelSprite, turretOffsetPx, scale), info.ZOffset + 2, palette, scale);
				}
				else
				{
					if (barrelSprite != null && !barrelSprite.Bounds.IsEmpty)
						yield return new UISpriteRenderable(barrelSprite, WPos.Zero, CenteredUiPos(pos, barrelSprite, turretOffsetPx, scale), info.ZOffset + 1, palette, scale);
					if (turretSprite != null && !turretSprite.Bounds.IsEmpty)
						yield return new UISpriteRenderable(turretSprite, WPos.Zero, CenteredUiPos(pos, turretSprite, turretOffsetPx, scale), info.ZOffset + 2, palette, scale);
				}
			}
		}

		IEnumerable<Rectangle> IActorPreview.ScreenBounds(WorldRenderer wr, WPos pos)
		{
			var visualOffset = info.VisualOffset;
			var body = string.IsNullOrEmpty(bodyName)
				? null
				: rendererWorld.GetSprite(bodyName, 0, bodyFacing, info.Facings, 0, false, allowHd: false);
			if (body != null && !body.Bounds.IsEmpty)
				yield return SpriteScreenBounds(wr, pos, body, visualOffset);

			if (!string.IsNullOrEmpty(info.Turret) || !string.IsNullOrEmpty(info.Barrel))
			{
				var turretOffsetPx = visualOffset
					+ Ra2VoxelMath.ProjectTurretOffsetPx(info.TurretOffset, bodyFacing, 0)
					+ Ra2VoxelMath.ProjectTurretOffsetPx(info.TurretPivotOffset, turretFacing, 0);
				if (!string.IsNullOrEmpty(info.Turret))
				{
					var turretSprite = rendererWorld.GetSprite(info.Turret, 0, turretFacing, info.Facings, 0, false, allowHd: false);
					if (turretSprite != null && !turretSprite.Bounds.IsEmpty)
						yield return SpriteScreenBounds(wr, pos, turretSprite, turretOffsetPx);
				}

				if (!string.IsNullOrEmpty(info.Barrel))
				{
					var barrelSprite = rendererWorld.GetSprite(info.Barrel, 0, turretFacing, info.Facings, 0, false, allowHd: false);
					if (barrelSprite != null && !barrelSprite.Bounds.IsEmpty)
						yield return SpriteScreenBounds(wr, pos, barrelSprite, turretOffsetPx);
				}
			}
		}

		static Rectangle SpriteScreenBounds(WorldRenderer wr, WPos pos, Sprite sprite, float2 offsetPx)
		{
			var s = 0.5f * sprite.Size;
			var screenPos = wr.Screen3DPxPosition(pos) - new float3((int)s.X, (int)s.Y, s.Z) + sprite.Offset + new float3(offsetPx, 0f);
			return new Rectangle((int)screenPos.X, (int)screenPos.Y, (int)sprite.Size.X, (int)sprite.Size.Y);
		}
	}

	public sealed class WithRa2VoxelUnit : ConditionalTrait<WithRa2VoxelUnitInfo>,
		IRender, IAutoMouseBounds, IBodyMouseBounds, IActiveTick, IDockClientBody,
		INotifyOwnerChanged, INotifyEffectiveOwnerChanged
	{
		readonly Ra2VoxelRendererWorld rendererWorld;
		readonly string defaultBodyName;
		IFacing facing;
		Mobile mobile;
		Turreted turret;
		AttackTurreted attackTurreted;
		Aircraft aircraft;
		Ra2SquidParasiteVictim squidVictim;
		Armament[] armaments;
		IReloadModifier[] reloadModifiers;
		YrGattling yrGattling;
		Ra2DefenseAim turretAim;
		string cachedPaletteName;
		PaletteReference cachedPalette;
		bool isDocked;
		int chargeStage;
		int animTick;
		int animFrame;
		int frameCount = -1;
		int turretAnimTick;
		int turretAnimFrame;
		int turretFrameCount = -1;

		public WithRa2VoxelUnit(ActorInitializer init, WithRa2VoxelUnitInfo info)
			: base(info)
		{
			rendererWorld = init.World.WorldActor.Trait<Ra2VoxelRendererWorld>();
			defaultBodyName = info.ResolveBodyName(init.Self.Info);
		}

		protected override void Created(Actor self)
		{
			base.Created(self);
			facing = self.TraitOrDefault<IFacing>();
			mobile = self.TraitOrDefault<Mobile>();
			turret = self.TraitsImplementing<Turreted>().FirstOrDefault(t => t.Name == Info.TurretName);
			aircraft = self.TraitOrDefault<Aircraft>();
			squidVictim = self.TraitOrDefault<Ra2SquidParasiteVictim>();
			if (Info.ChargeTurrets != null && Info.ChargeTurrets.Length > 0)
			{
				armaments = self.TraitsImplementing<Armament>().ToArray();
				reloadModifiers = self.TraitsImplementing<IReloadModifier>().ToArray();
			}

			if (Info.AnimateTurretWhileFiring)
				yrGattling = self.TraitOrDefault<YrGattling>();

			if (Info.AimTurretPitch)
			{
				attackTurreted = self.TraitOrDefault<AttackTurreted>();
				turretAim = new Ra2DefenseAim();
			}

			if (Info.AnimateInAir || armaments != null || Info.AnimateTurretWhileFiring || Info.AimTurretPitch)
				self.World.AddActiveTick(self, this);
		}

		void IActiveTick.ActiveTick(Actor self)
		{
			if (IsTraitDisabled)
				return;

			if (Info.AnimateInAir)
			{
				var inAir = aircraft != null
					? !aircraft.AtLandAltitude
					: self.World.Map.DistanceAboveTerrain(self.CenterPosition) > WDist.Zero;

				if (!inAir)
				{
					animTick = 0;
					animFrame = 0;
				}
				else
				{
					if (frameCount < 0)
						frameCount = Math.Max(1, rendererWorld.GetFrameCount(defaultBodyName));

					if (frameCount > 1 && ++animTick >= Math.Max(1, Info.AnimationTickRate))
					{
						animTick = 0;
						animFrame = (animFrame + 1) % frameCount;
					}
				}
			}

			if (armaments != null)
			{
				Armament arm = null;
				for (var i = 0; i < armaments.Length; i++)
				{
					if (!armaments[i].IsTraitDisabled)
					{
						arm = armaments[i];
						break;
					}
				}

				if (arm == null || arm.FireDelay <= 0)
					chargeStage = 0;
				else
				{
					var reload = (decimal)arm.Weapon.ReloadDelay;
					for (var i = 0; i < reloadModifiers.Length; i++)
						reload *= reloadModifiers[i].GetReloadModifier() / 100m;
					chargeStage = Ra2PrismMath.ChargeStage(arm.FireDelay, (int)reload);
				}
			}

			if (Info.AnimateTurretWhileFiring && !string.IsNullOrEmpty(CurrentTurretName))
			{
				if (yrGattling != null && yrGattling.IsSpinning)
				{
					if (turretFrameCount < 0)
						turretFrameCount = Math.Max(1, rendererWorld.GetFrameCount(CurrentTurretName));

					var stepTicks = yrGattling.Stage >= 2 ? 1 : yrGattling.Stage == 1 ? 2 : 3;
					if (turretFrameCount > 1 && ++turretAnimTick >= stepTicks)
					{
						turretAnimTick = 0;
						turretAnimFrame = (turretAnimFrame + 1) % turretFrameCount;
					}
				}
				else
				{
					turretAnimTick = 0;
					turretAnimFrame = 0;
				}
			}

			if (Info.AimTurretPitch && turretAim != null)
			{
				var desiredPitch = 16384;
				if (attackTurreted != null && attackTurreted.IsAiming && !attackTurreted.IsTraitPaused)
				{
					var target = attackTurreted.RequestedTarget.IsValidFor(self)
						? attackTurreted.RequestedTarget
						: attackTurreted.OpportunityTarget;
					if (target.IsValidFor(self))
					{
						var origin = self.CenterPosition + (turret != null ? turret.Position(self) : WVec.Zero);
						var delta = attackTurreted.GetTargetPosition(origin, target) - origin;
						if (delta.Z > 128)
							desiredPitch = Ra2DefenseAim.AntiAirPitch(delta.X / 4, delta.Y / 4, delta.Z / 4);
					}
				}

				turretAim.Aim(desiredPitch, self.World.WorldTick);
			}
		}

		void IDockClientBody.PlayDockAnimation(Actor self, Action after)
		{
			isDocked = true;
			after?.Invoke();
		}

		void IDockClientBody.PlayReverseDockAnimation(Actor self, Action after)
		{
			isDocked = false;
			after?.Invoke();
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			cachedPalette = null;
			cachedPaletteName = null;
		}

		void INotifyEffectiveOwnerChanged.OnEffectiveOwnerChanged(Actor self, Player oldEffectiveOwner, Player newEffectiveOwner)
		{
			cachedPalette = null;
			cachedPaletteName = null;
		}

		string CurrentBodyName => isDocked && !string.IsNullOrEmpty(Info.DockBody) ? Info.DockBody : defaultBodyName;

		string CurrentTurretName
		{
			get
			{
				if (Info.ChargeTurrets != null && chargeStage > 0 && chargeStage <= Info.ChargeTurrets.Length)
					return Info.ChargeTurrets[chargeStage - 1];

				return Info.Turret;
			}
		}

		PaletteReference GetPalette(Actor self, WorldRenderer wr)
		{
			var owner = self.EffectiveOwner != null && self.EffectiveOwner.Disguised
				? self.EffectiveOwner.Owner
				: self.Owner;

			var paletteName = Info.IsPlayerPalette ? Info.Palette + owner.InternalName : Info.Palette;
			if (cachedPalette == null || cachedPaletteName != paletteName)
			{
				cachedPaletteName = paletteName;
				cachedPalette = wr.Palette(paletteName);
			}

			return cachedPalette;
		}

		byte GetRampIndex(Actor self, WPos pos, int heightAboveTerrain)
		{
			// Only tilt on ground ramps, not while parachuting or airborne
			if (heightAboveTerrain > 64)
				return 0;

			var map = self.World.Map;
			var cell = map.CellContaining(pos);
			return map.Ramp.Contains(cell) ? map.Ramp[cell] : (byte)0;
		}

		internal void QueueMissingSprites(Actor self, Ra2VoxelRendererWorld worldRenderer, Dictionary<Ra2VoxelRendererWorld.CacheKey, Sprite> activeCache, int hdScale)
		{
			if (IsTraitDisabled || self.IsDead)
				return;

			var pos = self.CenterPosition;
			var height = self.World.Map.DistanceAboveTerrain(pos).Length;
			var rampIndex = GetRampIndex(self, pos, height);
			var facings = rampIndex == 0 ? Info.Facings : Info.RampFacings;
			var bodyFacing = facing?.Facing ?? WAngle.Zero;
			var turretFacing = turret != null ? turret.WorldOrientation.Yaw : bodyFacing;
			if (Info.TurretSpins)
			{
				var spinAngle = (long)self.World.WorldTick * self.World.Timestep * Info.TurretSpinRate / 16;
				turretFacing = new WAngle((int)spinAngle & 1023);
			}

			var pitch = Info.UseActorPitchRoll ? self.Orientation.Pitch : WAngle.Zero;
			var turretPitch = pitch;
			if (Info.AimTurretPitch && turretAim != null)
			{
				var elevRa2 = 16384 - turretAim.Current(self.World.WorldTick);
				turretPitch = new WAngle(Math.Clamp(elevRa2 / 64, 0, 192));
			}

			var roll = (Info.UseActorPitchRoll ? self.Orientation.Roll : WAngle.Zero) + (squidVictim?.CurrentRoll ?? WAngle.Zero);
			var bodyName = CurrentBodyName;
			if (!string.IsNullOrEmpty(bodyName))
			{
				worldRenderer.QueueSpriteIfMissing(activeCache, hdScale, bodyName, animFrame, bodyFacing, facings, rampIndex, false, pitch, roll);
				if (Info.ShowShadow)
					worldRenderer.QueueSpriteIfMissing(activeCache, hdScale, bodyName, animFrame, bodyFacing, facings, rampIndex, true, pitch, roll);
			}

			var turretName = CurrentTurretName;
			if (!string.IsNullOrEmpty(turretName))
				worldRenderer.QueueSpriteIfMissing(activeCache, hdScale, turretName, turretAnimFrame, turretFacing, facings, rampIndex, false, turretPitch, roll, Info.TurretPitchPivot);

			if (!string.IsNullOrEmpty(Info.Barrel))
				worldRenderer.QueueSpriteIfMissing(activeCache, hdScale, Info.Barrel, turretAnimFrame, turretFacing, facings, rampIndex, false, turretPitch, roll, Info.TurretPitchPivot);
		}

		IEnumerable<IRenderable> IRender.Render(Actor self, WorldRenderer wr)
		{
			if (IsTraitDisabled || self.IsDead)
				return SpriteRenderable.None;

			var pos = self.CenterPosition;
			var height = self.World.Map.DistanceAboveTerrain(pos).Length;
			var groundPos = height != 0 ? new WPos(pos.X, pos.Y, pos.Z - height) : pos;
			if (Info.HoverBob && squidVictim?.IsGrabbed != true)
			{
				// RA2 1.006 HoverLocomotionClass: period = (moving ? 1.0: 1.1) * HoverBob(0.04) * 900 = 36 / 39 ticks.
				var isMoving = mobile != null && (mobile.CurrentMovementTypes & MovementType.Horizontal) != 0;
				var period = isMoving ? 36 : 39;
				var phase = (self.World.WorldTick + (int)(self.ActorID * 2)) % period;
				var bobZ = 48 + (int)Math.Round(Math.Sin(phase * (2.0 * Math.PI) / period) * 24.0);
				pos += new WVec(0, 0, bobZ);
			}

			var rampIndex = GetRampIndex(self, pos, height);
			var bodyFacing = facing?.Facing ?? WAngle.Zero;
			var turretFacing = turret != null ? turret.WorldOrientation.Yaw : bodyFacing;
			if (Info.TurretSpins)
			{
				// RA2 native frame is 16 ms (Ra2PathTiming.ReferenceTimestep); 8/256 turn per frame = 32 WAngle/frame.
				var spinAngle = (long)self.World.WorldTick * self.World.Timestep * Info.TurretSpinRate / 16;
				turretFacing = new WAngle((int)spinAngle & 1023);
			}
			var pitch = Info.UseActorPitchRoll ? self.Orientation.Pitch : WAngle.Zero;
			var turretPitch = pitch;
			if (Info.AimTurretPitch && turretAim != null)
			{
				var elevRa2 = 16384 - turretAim.Current(self.World.WorldTick);
				turretPitch = new WAngle(Math.Clamp(elevRa2 / 64, 0, 192));
			}

			var roll = (Info.UseActorPitchRoll ? self.Orientation.Roll : WAngle.Zero) + (squidVictim?.CurrentRoll ?? WAngle.Zero);
			var palette = GetPalette(self, wr);
			if (Info.SkipBody && turret != null)
				pos += turret.Info.Offset;

			return BuildRenderables(
				rendererWorld, Info, CurrentBodyName, CurrentTurretName, animFrame,
				pos, groundPos, height, bodyFacing, turretFacing, rampIndex, pitch, roll, palette, turretAnimFrame, turretPitch);
		}

		IEnumerable<Rectangle> IRender.ScreenBounds(Actor self, WorldRenderer wr)
		{
			if (IsTraitDisabled || self.IsDead)
				yield break;

			var bounds = ComputeRenderScreenBounds(self, wr);
			if (!bounds.IsEmpty)
				yield return bounds;
		}

		Rectangle IAutoMouseBounds.AutoMouseoverBounds(Actor self, WorldRenderer wr)
		{
			return IsTraitDisabled || self.IsDead ? Rectangle.Empty : ComputeBodyMouseBounds(self, wr);
		}

		Rectangle IBodyMouseBounds.BodyMouseBounds(Actor self, WorldRenderer wr)
		{
			return IsTraitDisabled || self.IsDead ? Rectangle.Empty : ComputeBodyMouseBounds(self, wr);
		}

		Rectangle ComputeBodyMouseBounds(Actor self, WorldRenderer wr)
		{
			if (Info.SkipBody || string.IsNullOrEmpty(CurrentBodyName))
				return Rectangle.Empty;

			var pos = self.CenterPosition;
			var height = self.World.Map.DistanceAboveTerrain(pos).Length;
			var rampIndex = GetRampIndex(self, pos, height);
			var facings = rampIndex == 0 ? Info.Facings : Info.RampFacings;
			var pitch = Info.UseActorPitchRoll ? self.Orientation.Pitch : WAngle.Zero;
			var roll = (Info.UseActorPitchRoll ? self.Orientation.Roll : WAngle.Zero) + (squidVictim?.CurrentRoll ?? WAngle.Zero);
			var screenPos = wr.Screen3DPxPosition(pos);
			return rendererWorld.GetProjectedBounds(
				CurrentBodyName, animFrame, facing?.Facing ?? WAngle.Zero, facings, rampIndex, false,
				screenPos, Info.VisualOffset, padding: 1, pitch: pitch, roll: roll);
		}

		Rectangle ComputeRenderScreenBounds(Actor self, WorldRenderer wr)
		{
			var pos = self.CenterPosition;
			var height = self.World.Map.DistanceAboveTerrain(pos).Length;
			var groundPos = height != 0 ? new WPos(pos.X, pos.Y, pos.Z - height) : pos;
			var rampIndex = GetRampIndex(self, pos, height);
			var facings = rampIndex == 0 ? Info.Facings : Info.RampFacings;
			var bodyFacing = facing?.Facing ?? WAngle.Zero;
			var turretFacing = turret != null ? turret.WorldOrientation.Yaw : bodyFacing;
			var pitch = Info.UseActorPitchRoll ? self.Orientation.Pitch : WAngle.Zero;
			var roll = (Info.UseActorPitchRoll ? self.Orientation.Roll : WAngle.Zero) + (squidVictim?.CurrentRoll ?? WAngle.Zero);
			if (Info.SkipBody && turret != null)
				pos += turret.Info.Offset;

			var screenPos = wr.Screen3DPxPosition(pos);
			var union = Rectangle.Empty;
			const int CullingPadding = 4;

			if (!Info.SkipBody && !string.IsNullOrEmpty(CurrentBodyName))
			{
				union = UnionNonEmpty(union, rendererWorld.GetProjectedBounds(
					CurrentBodyName, animFrame, bodyFacing, facings, rampIndex, false,
					screenPos, Info.VisualOffset, padding: CullingPadding, pitch: pitch, roll: roll));

				if (Info.ShowShadow)
				{
					var groundScreenPos = height != 0 ? wr.Screen3DPxPosition(groundPos) : screenPos;
					union = UnionNonEmpty(union, rendererWorld.GetProjectedBounds(
						CurrentBodyName, animFrame, bodyFacing, facings, rampIndex, true,
						groundScreenPos, Info.VisualOffset, padding: CullingPadding, pitch: pitch, roll: roll));
				}
			}

			var hasTurret = !string.IsNullOrEmpty(CurrentTurretName);
			var hasBarrel = !string.IsNullOrEmpty(Info.Barrel);
			if (hasTurret || hasBarrel)
			{
				var turretOffsetPx = Info.VisualOffset
					+ Ra2VoxelMath.ProjectTurretOffsetPx(Info.TurretOffset, bodyFacing, rampIndex)
					+ Ra2VoxelMath.ProjectTurretOffsetPx(Info.TurretPivotOffset, turretFacing, rampIndex);

				if (hasTurret)
				{
					union = UnionNonEmpty(union, rendererWorld.GetProjectedBounds(
						CurrentTurretName, turretAnimFrame, turretFacing, facings, rampIndex, false,
						screenPos, turretOffsetPx, padding: CullingPadding, pitch: pitch, roll: roll, pitchPivot: Info.TurretPitchPivot));
				}

				if (hasBarrel)
				{
					union = UnionNonEmpty(union, rendererWorld.GetProjectedBounds(
						Info.Barrel, turretAnimFrame, turretFacing, facings, rampIndex, false,
						screenPos, turretOffsetPx, padding: CullingPadding, pitch: pitch, roll: roll, pitchPivot: Info.TurretPitchPivot));
				}
			}

			return union;
		}

		static Rectangle UnionNonEmpty(Rectangle a, Rectangle b)
		{
			if (a.IsEmpty)
				return b;
			if (b.IsEmpty)
				return a;
			return Rectangle.Union(a, b);
		}

		public static Sprite WithOffset(Sprite sprite, float2 offsetPx, float depthOffset)
		{
			if (offsetPx.X == 0f && offsetPx.Y == 0f && depthOffset == 0f)
				return sprite;

			return new Sprite(sprite.Sheet, sprite.Bounds, sprite.ZRamp, sprite.Offset + new float3(offsetPx, depthOffset), sprite.Channel, sprite.BlendMode, sprite.Scale);
		}

		public static float ResolveDepthOffset(float baseDepthOffset, float bodyBottomY)
		{
			return MathF.Max(baseDepthOffset, bodyBottomY + 1f);
		}

		public static float ResolveAirborneDepthOffset(float groundDepth, int heightAboveTerrain)
		{
			// WorldRenderer.Screen3DPosition keeps screenZ fixed to ground pos.Y while shifting screenY up by pos.Z;
			// advance GPU depth with altitude so rising/flying voxel aircraft clear tall buildings cleanly.
			return heightAboveTerrain > 0 ? groundDepth + heightAboveTerrain * 30f / 1448f : groundDepth;
		}

		public static IEnumerable<IRenderable> BuildRenderables(
			Ra2VoxelRendererWorld rendererWorld,
			WithRa2VoxelUnitInfo info,
			string bodyName,
			string turretName,
			int frame,
			WPos pos,
			WPos groundPos,
			int heightAboveTerrain,
			WAngle bodyFacing,
			WAngle turretFacing,
			byte rampIndex,
			WAngle pitch,
			WAngle roll,
			PaletteReference palette,
			int turretFrame = 0,
			WAngle? turretPitchOverride = null,
			bool allowHd = true)
		{
			var facings = rampIndex == 0 ? info.Facings : info.RampFacings;
			var visualOffset = info.VisualOffset;
			var bodySprite = string.IsNullOrEmpty(bodyName)
				? null
				: rendererWorld.GetSprite(bodyName, frame, bodyFacing, facings, rampIndex, false, pitch, roll, allowHd: allowHd);
			var bodyBottomY = bodySprite != null && !bodySprite.Bounds.IsEmpty
				? bodySprite.Offset.Y + 0.5f * bodySprite.Size.Y
				: 0f;
			var groundDepth = ResolveDepthOffset(info.DepthOffset, bodyBottomY);
			var depth = ResolveAirborneDepthOffset(groundDepth, heightAboveTerrain);

			if (info.ShowShadow && !string.IsNullOrEmpty(bodyName))
			{
				var shadowSprite = rendererWorld.GetSprite(bodyName, frame, bodyFacing, facings, rampIndex, true, pitch, roll, allowHd: allowHd);
				if (shadowSprite != null && !shadowSprite.Bounds.IsEmpty)
				{
					shadowSprite = WithOffset(shadowSprite, visualOffset, groundDepth - 0.5f);
					yield return new SpriteRenderable(
						shadowSprite, groundPos, WVec.Zero, info.ZOffset - 4, palette,
						1f, 1f, float3.Ones, TintModifiers.IgnoreWorldTint, true);
				}
			}

			if (bodySprite != null && !bodySprite.Bounds.IsEmpty)
			{
				bodySprite = WithOffset(bodySprite, visualOffset, depth);
				yield return new SpriteRenderable(
					bodySprite, pos, WVec.Zero, info.ZOffset, palette,
					1f, 1f, float3.Ones, TintModifiers.None, false);
			}

			var hasTurret = !string.IsNullOrEmpty(turretName);
			var hasBarrel = !string.IsNullOrEmpty(info.Barrel);
			if (!hasTurret && !hasBarrel)
				yield break;

			var turretOffsetPx = visualOffset
				+ Ra2VoxelMath.ProjectTurretOffsetPx(info.TurretOffset, bodyFacing, rampIndex)
				+ Ra2VoxelMath.ProjectTurretOffsetPx(info.TurretPivotOffset, turretFacing, rampIndex);
			var barrelOverTurret = Ra2VoxelMath.DrawBarrelOverTurret(turretFacing);

			var effectiveTurretPitch = turretPitchOverride ?? pitch;
			var turretSprite = hasTurret
				? rendererWorld.GetSprite(turretName, turretFrame, turretFacing, facings, rampIndex, false, effectiveTurretPitch, roll, info.TurretPitchPivot, allowHd: allowHd)
				: null;
			var barrelSprite = hasBarrel
				? rendererWorld.GetSprite(info.Barrel, turretFrame, turretFacing, facings, rampIndex, false, effectiveTurretPitch, roll, info.TurretPitchPivot, allowHd: allowHd)
				: null;

			if (barrelOverTurret)
			{
				if (turretSprite != null && !turretSprite.Bounds.IsEmpty)
				{
					yield return new SpriteRenderable(
						WithOffset(turretSprite, turretOffsetPx, depth + 0.5f), pos, WVec.Zero, info.ZOffset + 1, palette,
						1f, 1f, float3.Ones, TintModifiers.None, false);
				}

				if (barrelSprite != null && !barrelSprite.Bounds.IsEmpty)
				{
					yield return new SpriteRenderable(
						WithOffset(barrelSprite, turretOffsetPx, depth + 1f), pos, WVec.Zero, info.ZOffset + 2, palette,
						1f, 1f, float3.Ones, TintModifiers.None, false);
				}
			}
			else
			{
				if (barrelSprite != null && !barrelSprite.Bounds.IsEmpty)
				{
					yield return new SpriteRenderable(
						WithOffset(barrelSprite, turretOffsetPx, depth + 0.5f), pos, WVec.Zero, info.ZOffset + 1, palette,
						1f, 1f, float3.Ones, TintModifiers.None, false);
				}

				if (turretSprite != null && !turretSprite.Bounds.IsEmpty)
				{
					yield return new SpriteRenderable(
						WithOffset(turretSprite, turretOffsetPx, depth + 1f), pos, WVec.Zero, info.ZOffset + 2, palette,
						1f, 1f, float3.Ones, TintModifiers.None, false);
				}
			}
		}
	}
}
