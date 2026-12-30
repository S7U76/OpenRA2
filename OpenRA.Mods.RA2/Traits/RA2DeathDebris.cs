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
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Mods.RA2.Warheads;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Red Alert 2 1.006 TechnoClass::Receive_Damage death debris spawner.")]
	public class RA2DeathDebrisInfo : ConditionalTraitInfo, IRulesetLoaded
	{
		[WeaponReference]
		public readonly string[] Weapons = Array.Empty<string>();

		public readonly int[] Pieces = { 0, 0 };
		public readonly int[] Maximums = Array.Empty<int>();

		public RA2DebrisInfo[] Debris { get; private set; }
		public bool HasVoxelDebris { get; private set; }

		public override object Create(ActorInitializer init) => new RA2DeathDebris(this);

		public override void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			base.RulesetLoaded(rules, ai);
			if (Pieces.Length != 2 || Pieces[0] < 0 || Pieces[1] < Pieces[0])
				throw new YamlException("Invalid death debris piece bounds.");

			if (Maximums.Length != 0 && Maximums.Length != Weapons.Length)
				throw new YamlException("Death debris Maximums length must match Weapons length.");

			for (var i = 0; i < Maximums.Length; i++)
				if (Maximums[i] <= 0)
					throw new YamlException("Death debris Maximums entries must be positive.");

			var debris = new RA2DebrisInfo[Weapons.Length];
			var hasVoxel = false;
			for (var i = 0; i < Weapons.Length; i++)
			{
				var name = Weapons[i].ToLowerInvariant();
				if (!rules.Weapons.TryGetValue(name, out var weapon) || weapon.Projectile is not RA2DebrisInfo d || string.IsNullOrEmpty(d.Image))
					throw new YamlException("Death debris requires an RA2Debris weapon with a valid Image: " + Weapons[i]);

				debris[i] = d;
				if (d.Voxel)
					hasVoxel = true;
			}

			Debris = debris;
			HasVoxelDebris = hasVoxel;
		}
	}

	public class RA2DeathDebris : ConditionalTrait<RA2DeathDebrisInfo>, INotifyKilled
	{
		public RA2DeathDebris(RA2DeathDebrisInfo info)
			: base(info) { }

		void INotifyKilled.Killed(Actor self, AttackInfo attack)
		{
			if (attack.Damage.DamageTypes.Contains("TemporalErase"))
				return;

			SpawnDebris(self);
		}

		public int SpawnDebris(Actor self)
		{
			if (IsTraitDisabled || !self.IsInWorld || Info.Debris.Length == 0 || Info.Pieces[1] <= 0)
				return 0;

			var world = self.World;
			var centerPos = self.CenterPosition;
			var cell = world.Map.CellContaining(centerPos);

			// If Get_Height() <= 10 leptons and cell LandType == Water (not elevated on a bridge), suppress all debris.
			var origin = Rocketeer.FromWorld(centerPos);
			var groundPos = centerPos - new WVec(0, 0, world.Map.DistanceAboveTerrain(centerPos).Length);
			var floorZ = Rocketeer.FromWorld(groundPos).Z;
			var onBridge = self.Location.Layer == CustomMovementLayerType.ElevatedBridge
				|| ((JumpjetBridgeMap.For(world).Flags(cell) & 0x100) != 0 && origin.Z >= floorZ + 198);
			var heightLeptons = onBridge ? origin.Z - floorZ + 208 : origin.Z - floorZ;
			if (!onBridge && heightLeptons <= 10 && world.Map.Contains(cell) && world.Map.GetTerrainInfo(cell).Type == "Water")
				return 0;

			// TechnoClass::Receive_Damage: Random_Ranged(MinDebris, MaxDebris - 1).
			var maxInclusive = Info.Pieces[1] - 1;
			if (maxInclusive < Info.Pieces[0])
				return 0;

			var random = world.SharedRandom;
			var remaining = random.Next(Info.Pieces[0], maxInclusive + 1);
			if (remaining <= 0)
				return 0;

			var ownerName = self.Owner.InternalName;
			var spawned = new RA2Debris[remaining];
			var spawnedCount = 0;

			if (Info.HasVoxelDebris)
			{
				// Cycles through DebrisTypes while (remaining > 0), spawning min(remaining, rand % (DebrisMaximums[idx] + 1)).
				var idx = 0;
				while (remaining > 0)
				{
					var d = Info.Debris[idx];
					if (d.Voxel)
					{
						var maxCap = idx < Info.Maximums.Length ? Info.Maximums[idx] : remaining;
						var batch = Math.Min(remaining, random.Next(maxCap + 1));
						for (var j = 0; j < batch; j++)
							spawned[spawnedCount++] = new RA2Debris(d, world, centerPos, ownerName);

						remaining -= batch;
					}

					if (++idx >= Info.Debris.Length)
						idx = 0;
				}
			}
			else
			{
				// Uniformly picks from DebrisAnims (or MetallicDebris) at Center_Coord() + (0, 0, 20) leptons.
				for (var i = 0; i < remaining; i++)
				{
					var d = Info.Debris[random.Next(Info.Debris.Length)];
					spawned[spawnedCount++] = new RA2Debris(d, world, centerPos, ownerName);
				}
			}

			if (spawnedCount > 0)
			{
				world.AddFrameEndTask(w =>
				{
					for (var i = 0; i < spawnedCount; i++)
						w.Add(spawned[i]);
				});
			}

			return spawnedCount;
		}
	}

	[Desc("Red Alert 2 1.006 BounceClass, AnimClass::Bounce_AI, and VoxelAnimClass::AI debris physics.")]
	public class RA2DebrisInfo : IProjectileInfo, IRulesetLoaded<WeaponInfo>
	{
		public readonly string Image = null;
		public readonly bool Voxel = false;
		public readonly int MaxXYVel = 25;
		public readonly int[] ZVelocity = { 25, 44 };
		public readonly float Gravity = 1.4f;
		public readonly int Duration = 75;
		public readonly int Elasticity = 0;
		public readonly int[] AngularVelocity = { 0, 0 };
		public readonly int[] RandomRate = { 220, 600 };
		public readonly string ExpireSequence = null;
		public readonly string[] ExpireSounds = Array.Empty<string>();
		public readonly bool ExpireTwlt36Smudge = false;
		public readonly bool Smoke = false;
		public readonly int TrailerSeparation = 2;

		public WeaponInfo Weapon { get; private set; }

		public void RulesetLoaded(Ruleset rules, WeaponInfo weapon)
		{
			if (MaxXYVel < 0 || Gravity <= 0f || Duration <= 0
				|| ZVelocity.Length != 2 || ZVelocity[0] < 0 || ZVelocity[1] < ZVelocity[0]
				|| RandomRate.Length != 2 || RandomRate[0] <= 0 || RandomRate[1] < RandomRate[0]
				|| AngularVelocity.Length != 2 || AngularVelocity[0] < 0 || AngularVelocity[1] < AngularVelocity[0]
				|| Elasticity < 0 || Elasticity > 100 || TrailerSeparation <= 0)
				throw new YamlException("Invalid RA2Debris physics configuration.");

			Weapon = weapon;
		}

		public IProjectile Create(ProjectileArgs args) =>
			new RA2Debris(this, args.SourceActor.World, args.Source, args.SourceActor.Owner.InternalName);
	}

	public class RA2Debris : IProjectile, ISync
	{
		const double DegToRad = 0.0174528;
		const int BridgeHeightLeptons = 208;
		static readonly string[] WaterSplashSounds = { "gexpwasa.wav", "gexpwasb.wav" };

		readonly RA2DebrisInfo info;
		readonly string ownerPaletteName;
		readonly Animation animation;
		readonly int animationInterval;

		// Native RA2 BounceClass floating-point coordinates and velocities (leptons and leptons/frame).
		double x, y, z;
		double vx, vy, vz;
		double qx, qy, qz, qw;
		double spinX, spinY, spinZ, spinW;

		[Sync]
		WPos pos;

		[Sync]
		int age;

		[Sync]
		bool removed;

		int animationTick;
		PaletteReference cachedVoxelPalette;

		public WPos Position => pos;
		public bool IsRemoved => removed;
		public int Age => age;

		public RA2Debris(RA2DebrisInfo info, World world, WPos origin, string ownerInternalName)
		{
			this.info = info;
			ownerPaletteName = "player" + ownerInternalName;

			var random = world.SharedRandom;
			var nativeOrigin = Rocketeer.FromWorld(origin);
			var floorZ = FloorHeightLeptons(world, nativeOrigin.X, nativeOrigin.Y);

			// AnimClass spawns at +30 Z leptons (+20 in TechnoClass::Receive_Damage + 10 in AnimClass ctor);
			// VoxelAnimClass spawns at Center_Coord Z (clamped at or above terrain floor).
			var startZ = info.Voxel ? Math.Max(nativeOrigin.Z, floorZ) : Math.Max(nativeOrigin.Z + 30, floorZ + 10);
			x = nativeOrigin.X;
			y = nativeOrigin.Y;
			z = startZ;
			pos = Rocketeer.ToWorld(new JumpjetPosition((int)x, (int)y, (int)z));

			// AnimClass and VoxelAnimClass: independent box sampling in [-MaxXYVel, +MaxXYVel - 1].
			var spanXY = info.MaxXYVel * 2;
			vx = spanXY > 0 ? random.Next(spanXY) - info.MaxXYVel : 0;
			vy = spanXY > 0 ? random.Next(spanXY) - info.MaxXYVel : 0;
			vz = random.Next(info.ZVelocity[0], info.ZVelocity[1] + 1);

			animationInterval = Math.Max(1, 900 / random.Next(info.RandomRate[0], info.RandomRate[1] + 1));

			if (info.Voxel)
			{
				InitSpinQuaternion(random);
			}
			else
			{
				qw = 1.0;
				spinW = 1.0;
				if (world.Map?.Sequences != null
					&& world.Map.Sequences.Images.Contains("death-debris")
					&& world.Map.Sequences.HasSequence("death-debris", info.Image))
				{
					animation = new Animation(world, "death-debris");
					animation.PlayRepeating(info.Image);
				}
			}
		}

		void InitSpinQuaternion(MersenneTwister random)
		{
			// BounceClass::Init: random normalized 3D axis + angular velocity quaternion, random initial orientation.
			var iyaw = random.Next(1024) * (2.0 * Math.PI / 1024.0);
			var ipitch = random.Next(1024) * (2.0 * Math.PI / 1024.0);
			var cy = Math.Cos(iyaw * 0.5);
			var sy = Math.Sin(iyaw * 0.5);
			var cp = Math.Cos(ipitch * 0.5);
			var sp = Math.Sin(ipitch * 0.5);
			qx = cy * sp;
			qy = sy * sp;
			qz = sy * cp;
			qw = cy * cp;

			if (info.AngularVelocity[1] <= 0)
			{
				spinW = 1.0;
				return;
			}

			double ax = random.Next(-65535, 65536);
			double ay = random.Next(-65535, 65536);
			double az = random.Next(-65535, 65536);
			var len = Math.Sqrt(ax * ax + ay * ay + az * az);
			if (len > 1e-6)
			{
				ax /= len;
				ay /= len;
				az /= len;
			}
			else
			{
				az = 1.0;
			}

			var minDeg = (double)info.AngularVelocity[0];
			var maxDeg = (double)info.AngularVelocity[1];
			var omegaDeg = minDeg + (maxDeg - minDeg) * (random.Next(65536) / 65535.0);
			var halfAngle = omegaDeg * DegToRad * 0.5;
			var s = Math.Sin(halfAngle);
			spinX = ax * s;
			spinY = ay * s;
			spinZ = az * s;
			spinW = Math.Cos(halfAngle);
		}

		static int FloorHeightLeptons(World world, double nx, double ny)
		{
			var wp = Rocketeer.ToWorld(new JumpjetPosition((int)nx, (int)ny, 0));
			return (wp.Z - world.Map.DistanceAboveTerrain(wp).Length) * 104 / 724;
		}

		public void Tick(World world)
		{
			if (removed)
				return;

			age++;

			if (animation != null && ++animationTick >= animationInterval)
			{
				animation.Tick();
				animationTick = 0;
			}

			// VoxelAnimClass::AI: Duration counts down; when <= 0, expires.
			if (info.Voxel && age > info.Duration)
			{
				Expire(world);
				return;
			}

			// Smoke trailer: AnimClass::AI spawns TrailerAnim (SMOKEY2) every TrailerSeperation frames;
			// VoxelAnimClass::AI spawns on even frames if TrailerAnim is set.
			if (info.Smoke && age % info.TrailerSeparation == 0)
			{
				var trailPos = pos;
				world.AddFrameEndTask(w =>
				{
					if (w.Map?.Sequences != null)
						w.Add(new SpriteEffect(trailPos, w, "smokey2", "idle", "effect"));
				});
			}

			var bounceResult = StepBouncePhysics(world);
			pos = Rocketeer.ToWorld(new JumpjetPosition((int)x, (int)y, (int)z));

			if (!info.Voxel)
			{
				// AnimClass::AI: all stock RA2 SHP debris have Elasticity == 0, so impact returns 2 (or 1) and expires.
				if (bounceResult == 1 || bounceResult == 2)
					Expire(world);
			}
			else
			{
				// Bounce result 2 (Total_Speed < 2.5) or bouncing onto water immediately terminates the voxel debris.
				if (bounceResult == 2)
				{
					Expire(world);
				}
				else if (bounceResult == 1)
				{
					var cell = world.Map.CellContaining(pos);
					var floorZ = FloorHeightLeptons(world, x, y);
					var onBridge = (JumpjetBridgeMap.For(world).Flags(cell) & 0x100) != 0 && (int)z >= floorZ + BridgeHeightLeptons - 10;
					if (!onBridge && world.Map.Contains(cell) && world.Map.GetTerrainInfo(cell).Type == "Water")
						Expire(world);
				}
			}
		}

		int StepBouncePhysics(World world)
		{
			var prevX = x;
			var prevY = y;
			var prevZ = z;
			var prevVx = vx;
			var prevVy = vy;
			var prevVz = vz;

			vz -= info.Gravity;
			x += vx;
			y += vy;
			z += vz;

			var prevWorld = Rocketeer.ToWorld(new JumpjetPosition((int)prevX, (int)prevY, (int)prevZ));
			var nextWorld = Rocketeer.ToWorld(new JumpjetPosition((int)x, (int)y, (int)z));
			var prevCell = world.Map.CellContaining(prevWorld);
			var nextCell = world.Map.CellContaining(nextWorld);

			var groundZ = FloorHeightLeptons(world, x, y);
			var bridgeZ = groundZ + BridgeHeightLeptons;
			var hasBridge = (JumpjetBridgeMap.For(world).Flags(prevCell) & 0x100) != 0
				|| (JumpjetBridgeMap.For(world).Flags(nextCell) & 0x100) != 0;

			var hitBridgeTop = false;
			var hitBridgeBottom = false;
			if (hasBridge)
			{
				if ((int)z < bridgeZ && (int)prevZ >= bridgeZ)
					hitBridgeTop = true;
				else if ((int)z >= bridgeZ && (int)prevZ < bridgeZ)
					hitBridgeBottom = true;
			}

			var bounced = false;
			if ((int)z < groundZ)
			{
				if (hitBridgeTop)
					z = bridgeZ;
				else if (hitBridgeBottom)
					z = bridgeZ - 20;
				else
					z = groundZ;

				bounced = true;
			}
			else if (hitBridgeTop)
			{
				z = bridgeZ;
				bounced = true;
			}
			else if (hitBridgeBottom)
			{
				z = bridgeZ - 20;
				bounced = true;
			}

			var status = 0;
			if (bounced)
			{
				var e = info.Elasticity / 100.0;
				var rampIndex = !hitBridgeTop && !hitBridgeBottom && world.Map.Ramp.Contains(nextCell)
					? world.Map.Ramp[nextCell]
					: (byte)0;

				if (rampIndex != 0 && rampIndex < Ra2VoxelMath.RampMatrices.Length)
				{
					var rampMat = Ra2VoxelMath.GetRampMatrix(rampIndex);
					var local = rampMat.InverseRotateVector(new float3((float)vx, (float)-vy, (float)vz));
					var reflected = rampMat.TransformVector(new float3((float)(local.X * e), (float)(local.Y * e), (float)(-local.Z * e)));
					vx = reflected.X;
					vy = -reflected.Y;
					vz = reflected.Z;
				}
				else
				{
					vx *= e;
					vy *= e;
					vz = -vz * e;
				}

				// BounceClass::AI: negate angular velocity axis on bounce.
				spinX = -spinX;
				spinY = -spinY;
				spinZ = -spinZ;

				// BounceClass::AI: sheer cliff (> 1 height level rise) horizontal reflection.
				if (world.Map.Contains(prevCell) && world.Map.Contains(nextCell)
					&& world.Map.Height[nextCell] - world.Map.Height[prevCell] > 1)
				{
					x = prevX;
					y = prevY;
					z = prevZ;
					vx = -prevVx * e;
					vy = -prevVy * e;
					vz = prevVz * e;
				}

				status = 1;
			}

			// Advance orientation quaternion: CurrentQuat = Normalize(CurrentQuat * SpinQuat).
			if (info.Voxel && info.AngularVelocity[1] > 0)
			{
				var nx = qw * spinX + qx * spinW + qy * spinZ - qz * spinY;
				var ny = qw * spinY - qx * spinZ + qy * spinW + qz * spinX;
				var nz = qw * spinZ + qx * spinY - qy * spinX + qz * spinW;
				var nw = qw * spinW - qx * spinX - qy * spinY - qz * spinZ;
				var norm = Math.Sqrt(nx * nx + ny * ny + nz * nz + nw * nw);
				if (norm > 1e-9)
				{
					qx = nx / norm;
					qy = ny / norm;
					qz = nz / norm;
					qw = nw / norm;
				}
			}

			// BounceClass::Total_Speed & threshold < 2.5:
			// Stops immediately once total speed drops below 2.5 leptons/frame so elastic debris never spins in place.
			var currentFloorZ = FloorHeightLeptons(world, x, y);
			var heightAbove = (int)(z - currentFloorZ);
			if (hasBridge && heightAbove >= BridgeHeightLeptons)
				heightAbove -= BridgeHeightLeptons;
			if (heightAbove < 0)
				heightAbove = 0;

			var ix = (int)vx;
			var iy = (int)vy;
			var iz = (int)(heightAbove * info.Gravity + vz);
			var totalSpeed = (int)Math.Sqrt(ix * ix + iy * iy + iz * iz);
			if (totalSpeed < 3)
				return 2;

			return status;
		}

		void Expire(World world)
		{
			if (removed)
				return;

			removed = true;
			var landing = pos;
			var cell = world.Map.CellContaining(landing);
			var floorZ = FloorHeightLeptons(world, x, y);
			var onBridge = (JumpjetBridgeMap.For(world).Flags(cell) & 0x100) != 0 && (int)z >= floorZ + BridgeHeightLeptons - 10;
			var isWater = !onBridge && world.Map.Contains(cell) && world.Map.GetTerrainInfo(cell).Type == "Water";

			// On land/bridge impact, apply warhead area damage (when configured); on water impact, zero damage + splash.
			if (!isWater && info.Weapon != null && info.Weapon.Warheads.Count > 0)
			{
				var warheadArgs = new WarheadArgs
				{
					Weapon = info.Weapon,
					Source = landing,
					SourceActor = world.WorldActor,
					ImpactPosition = landing,
					ImpactOrientation = WRot.None,
				};

				info.Weapon.Impact(Target.FromPos(landing), warheadArgs);
			}

			world.AddFrameEndTask(w =>
			{
				w.Remove(this);

				if (isWater)
				{
					// Rules->Wake (WAKE1) + Rules->SplashList[0] (H2O_EXP3 / small_watersplash + ExplosionWaterSmall).
					if (w.Map?.Sequences != null)
					{
						w.Add(new SpriteEffect(landing, w, "wake", "idle", "effect50alpha"));
						w.Add(new SpriteEffect(landing, w, "explosion", "small_watersplash", "effect"));
					}

					Game.Sound?.Play(SoundType.World, WaterSplashSounds, w, landing);
					return;
				}

				if (w.Map?.Sequences != null && !string.IsNullOrEmpty(info.ExpireSequence))
					w.Add(new SpriteEffect(landing, w, "explosion", info.ExpireSequence, "effect"));

				if (info.ExpireSounds.Length > 0)
					Game.Sound?.Play(SoundType.World, info.ExpireSounds, w, landing);

				if (info.ExpireTwlt36Smudge && w.Map?.Sequences != null)
					Ra2ImpactSmudgeWarhead.DelayTwlt36Smudge(w, landing);
			});
		}

		(WAngle Facing, WAngle Pitch, WAngle Roll) GetQuantizedVoxelAngles()
		{
			// Convert unit quaternion (qx, qy, qz, qw) to intrinsic ZYX Euler angles matching Ra2VoxelRendererWorld.GetSprite.
			var m00 = 1.0 - 2.0 * (qy * qy + qz * qz);
			var m10 = 2.0 * (qx * qy + qz * qw);
			var m20 = 2.0 * (qx * qz - qy * qw);
			var m21 = 2.0 * (qy * qz + qx * qw);
			var m22 = 1.0 - 2.0 * (qx * qx + qy * qy);

			var ra2Yaw = Math.Atan2(m10, m00);
			var openRaYawRad = ra2Yaw - 0.75 * Math.PI;
			var facingAngle = ((int)Math.Round(openRaYawRad * (1024.0 / (2.0 * Math.PI))) % 1024 + 1024) % 1024;

			var sinPitch = Math.Clamp(-m20, -1.0, 1.0);
			var pitchRad = -Math.Asin(sinPitch);
			var pitchAngle = ((int)Math.Round(pitchRad * (1024.0 / (2.0 * Math.PI))) % 1024 + 1024) % 1024;

			var rollRad = Math.Atan2(m21, m22);
			var rollAngle = ((int)Math.Round(rollRad * (1024.0 / (2.0 * Math.PI))) % 1024 + 1024) % 1024;

			return (new WAngle(facingAngle), new WAngle(pitchAngle), new WAngle(rollAngle));
		}

		public IEnumerable<IRenderable> Render(WorldRenderer wr)
		{
			if (removed || wr.World.FogObscures(pos))
				return SpriteRenderable.None;

			if (animation != null)
				return animation.Render(pos, wr.Palette("effect"));

			var voxelWorld = wr.World.WorldActor.TraitOrDefault<Ra2VoxelRendererWorld>();
			if (voxelWorld == null)
				return SpriteRenderable.None;

			cachedVoxelPalette ??= wr.Palette(ownerPaletteName);
			var (facing, pitch, roll) = GetQuantizedVoxelAngles();

			var height = wr.World.Map.DistanceAboveTerrain(pos).Length;
			var groundPos = height != 0 ? new WPos(pos.X, pos.Y, pos.Z - height) : pos;

			// Standalone voxel debris (TIRE, PIECE, GASTANK) do not apply HVA transforms;
			// tire.hva carries a large off-center translation that would make spinning tires orbit wildly.
			var shadowSprite = voxelWorld.GetSprite(info.Image, 0, facing, 16, 0, true, pitch, roll, ignoreHva: true);
			var bodySprite = voxelWorld.GetSprite(info.Image, 0, facing, 16, 0, false, pitch, roll, ignoreHva: true);
			if (bodySprite == null || bodySprite.Bounds.IsEmpty)
				return SpriteRenderable.None;

			var bodyRenderable = new SpriteRenderable(
				new Sprite(bodySprite.Sheet, bodySprite.Bounds, bodySprite.ZRamp, bodySprite.Offset + new float3(0f, 0f, 32f), bodySprite.Channel, bodySprite.BlendMode, bodySprite.Scale),
				pos, WVec.Zero, 0, cachedVoxelPalette, 1f, 1f, float3.Ones, TintModifiers.None, false);

			if (shadowSprite != null && !shadowSprite.Bounds.IsEmpty)
			{
				var shadowRenderable = new SpriteRenderable(
					new Sprite(shadowSprite.Sheet, shadowSprite.Bounds, shadowSprite.ZRamp, shadowSprite.Offset + new float3(0f, 0f, 31.5f), shadowSprite.Channel, shadowSprite.BlendMode, shadowSprite.Scale),
					groundPos, WVec.Zero, -4, cachedVoxelPalette, 1f, 1f, float3.Ones, TintModifiers.IgnoreWorldTint, false);
				return new IRenderable[] { shadowRenderable, bodyRenderable };
			}

			return new IRenderable[] { bodyRenderable };
		}
	}
}
