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
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Original RA2 building voxel poses, including barrel pitch and native recoil.")]
	public class WithRa2AimedTurretInfo : ConditionalTraitInfo, IRenderActorPreviewSpritesInfo,
		Requires<RenderSpritesInfo>, Requires<TurretedInfo>, Requires<AttackTurretedInfo>, Requires<ArmamentInfo>
	{
		[SequenceReference]
		public readonly string Sequence = "native-turret";
		public readonly bool Aimed = true;
		public readonly bool Cannon = false;
		public override object Create(ActorInitializer init) => new WithRa2AimedTurret(init.Self, this);

		public IEnumerable<IActorPreview> RenderPreviewSprites(ActorPreviewInitializer init, string image, int facings, PaletteReference p)
		{
			if (!EnabledByDefault) yield break;
			var turret = init.Actor.TraitInfo<TurretedInfo>();
			var facing = turret.WorldFacingFromInit(init);
			var anim = new Animation(init.World, image, facing);
			anim.PlayFetchIndex(Sequence, () => Aimed ? 8 * (Cannon ? 47 : 1) : 0);
			yield return new SpriteActorPreview(anim, () => WVec.Zero, () => !Aimed ? 1 : Cannon && BarrelInFront(facing()) ? 2 : 0, p);
		}

		internal static bool BarrelInFront(WAngle facing)
		{
			var native = (224 - facing.Angle / 4) & 255;
			var quadrant = (((native >> 5) + 1) >> 1) & 3;
			return quadrant == 1 || quadrant == 2;
		}
	}

	public class WithRa2AimedTurret : ConditionalTrait<WithRa2AimedTurretInfo>, ITick, INotifyAttack
	{
		readonly Turreted turret;
		readonly AttackTurreted attack;
		readonly Armament armament;
		readonly Ra2DefenseAim aim = new();
		int recoilStart = int.MinValue / 2;

		public WithRa2AimedTurret(Actor self, WithRa2AimedTurretInfo info) : base(info)
		{
			turret = self.TraitsImplementing<Turreted>().First();
			attack = self.Trait<AttackTurreted>();
			armament = self.TraitsImplementing<Armament>().FirstOrDefault(a => a.Info.Name == "primary")
				?? self.TraitsImplementing<Armament>().First();
			var rs = self.Trait<RenderSprites>();
			var animation = new Animation(self.World, rs.GetImage(self), () => turret.WorldOrientation.Yaw);
			animation.PlayFetchIndex(info.Sequence, () =>
			{
				if (!info.Aimed) return 0;
				var pitch = ((aim.Current(self.World.WorldTick) + 1024) >> 11) & 31;
				var recoil = info.Cannon ? Math.Clamp(self.World.WorldTick - recoilStart, 0, 46) : 0;
				return pitch * (info.Cannon ? 47 : 1) + recoil;
			});
			rs.Add(new AnimationWithOffset(animation, () => WVec.Zero, () => IsTraitDisabled,
				p => RenderUtils.ZOffsetFromCenter(self, p, !info.Aimed ? 1 : info.Cannon && WithRa2AimedTurretInfo.BarrelInFront(turret.WorldOrientation.Yaw) ? 2 : 0)));
			turret.QuantizedFacings = animation.CurrentSequence.Facings;
		}

		void ITick.Tick(Actor self)
		{
			if (!Info.Aimed || IsTraitDisabled || !attack.IsAiming || attack.IsTraitPaused || !turret.HasAchievedDesiredFacing) return;
			var target = attack.RequestedTarget.IsValidFor(self) ? attack.RequestedTarget : attack.OpportunityTarget;
			if (!target.IsValidFor(self)) return;
			var origin = self.CenterPosition + turret.Position(self);
			if (!Info.Cannon) origin += new WVec(0, 0, armament.Barrels[0].Offset.Z);
			var delta = attack.GetTargetPosition(origin, target) - origin;
			var x = delta.X / 4;
			var y = delta.Y / 4;
			var z = delta.Z / 4;
			var pitch = Info.Cannon
				? Ra2DefenseAim.CannonPitch((int)JumpjetMath.Sqrt((double)x * x + (double)y * y), z, armament.Weapon.Range.Length / 4)
				: Ra2DefenseAim.AntiAirPitch(x, y, z);
			aim.Aim(pitch, self.World.WorldTick);
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }
		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			if (Info.Cannon && a == armament) recoilStart = self.World.WorldTick;
		}
	}

	// RA2 1.006: FacingClass and building barrel pitch.
	public sealed class Ra2DefenseAim
	{
		static readonly float[] AsinTable = Ra2MathTables.BuildDefenseAsinTable();
		int desired = 16384, previous = 16384, start, duration;

		static double Asin(double value) => AsinTable[Math.Clamp(-(int)((value + 1f) * -2048f), 0, 4096)];

		public int Current(int tick)
		{
			var remaining = Math.Max(0, duration - (tick - start));
			var difference = (short)(desired - previous);
			return duration == 0 ? desired : (desired - difference / duration * remaining) & 65535;
		}

		public void Aim(int angle, int tick)
		{
			angle &= 65535;
			if (angle == desired) return;
			previous = Current(tick);
			desired = angle;
			duration = Math.Abs((int)(short)(desired - previous)) / 768;
			start = tick;
		}

		public static int AntiAirPitch(int x, int y, int z)
		{
			if (z == 0) return 16384;
			var horizontal = JumpjetMath.Sqrt((double)x * x + (double)y * y);
			var distance = (int)JumpjetMath.Sqrt((double)x * x + (double)y * y + (double)z * z);
			var angle = (int)(Asin(Math.Min(1, horizontal / Math.Max(1, distance))) * 16384 * .6366197723675814);
			return z < 0 ? (32768 - angle) & 65535 : angle;
		}

		public static int CannonPitch(int distance, int height, int range)
		{
			const double Gravity = 6;
			var speed = (int)JumpjetMath.Sqrt(range * Gravity * 1.2);
			if (TryCannonPitch(distance, height, speed, out var angle)) return angle;
			return TryCannonPitch(distance, height, speed * 10 / 8, out angle) ? angle : 16384;
		}

		static bool TryCannonPitch(int distance, int height, int speed, out int angle)
		{
			angle = 16384;
			if (distance <= 0) return true;
			var square = (double)speed * speed;
			var discriminant = square * square - 12 * square * height - 36.0 * distance * distance;
			if (discriminant < 0) return false;
			double Elevation(int h)
			{
				var d = square * square - 12 * square * h - 36.0 * distance * distance;
				var component = (square - 6 * h + JumpjetMath.Sqrt(d)) / (2 * (1 + (double)h * h / distance / distance));
				return Math.PI / 2 - Asin(JumpjetMath.Sqrt(component) / speed);
			}
			var elevation = Elevation(height);
			if (Elevation(height + 1) < elevation) elevation = -elevation;
			if (elevation < 0) elevation = 0;
			angle = (int)((elevation - Math.PI / 2) * -10430.060040584269) & 65535;
			return true;
		}
	}
}
