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
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Nuclear Missile support power using RA2 1.006 vertical GiantNukeUp/GiantNukeDown missile timing.")]
	public class Ra2NukePowerInfo : NukePowerInfo
	{
		public override object Create(ActorInitializer init) { return new Ra2NukePower(init.Self, this); }
	}

	sealed class Ra2NukePower : SupportPower
	{
		readonly Ra2NukePowerInfo info;
		BodyOrientation body;

		public Ra2NukePower(Actor self, Ra2NukePowerInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		protected override void Created(Actor self)
		{
			body = self.TraitOrDefault<BodyOrientation>();
			base.Created(self);
		}

		public override void Activate(Actor self, Order order, SupportPowerManager manager)
		{
			base.Activate(self, order, manager);
			PlayLaunchSounds();
			Activate(self, order.Target.CenterPosition);
		}

		public void Activate(Actor self, WPos targetPosition)
		{
			var palette = info.IsPlayerPalette ? info.MissilePalette + self.Owner.InternalName : info.MissilePalette;
			var skipAscent = info.SkipAscent || body == null;
			var launchPos = skipAscent ? WPos.Zero : self.CenterPosition + body.LocalToWorld(info.SpawnOffset);

			var missile = new Ra2NukeLaunch(
				self.Owner, info.MissileImage, info.WeaponInfo, palette, info.MissileUp, info.MissileDown,
				launchPos, targetPosition, info.MissileDelay, skipAscent,
				info.TrailImage, info.TrailSequences, info.TrailPalette, info.TrailUsePlayerPalette, info.TrailDelay, info.TrailInterval,
				info.TrailUpOffset, info.TrailDownOffset);

			var totalFlightTicks = missile.TotalFlightTicks;
			self.World.AddFrameEndTask(w => w.Add(missile));

			if (info.CameraRange != WDist.Zero)
			{
				var type = info.RevealGeneratedShroud ? Shroud.SourceType.Visibility
					: Shroud.SourceType.PassiveVisibility;

				self.World.AddFrameEndTask(w => w.Add(new RevealShroudEffect(targetPosition, info.CameraRange, type, self.Owner, info.CameraRelationships,
					Math.Max(0, totalFlightTicks - info.CameraSpawnAdvance), info.CameraSpawnAdvance + info.CameraRemoveDelay)));
			}

			if (Info.DisplayBeacon)
			{
				var owner = self.Owner;
				var beacon = new Beacon(
					owner,
					targetPosition,
					Info.BeaconPaletteIsPlayerPalette,
					Info.BeaconPalette,
					Info.BeaconImage,
					Info.BeaconPoster,
					Info.BeaconPosterPalette,
					Info.BeaconSequence,
					Info.ArrowSequence,
					Info.CircleSequence,
					Info.ClockSequence,
					() => missile.FractionComplete,
					Info.BeaconDelay,
					Math.Max(1, totalFlightTicks - info.BeaconRemoveAdvance),
					() => CanSeeTargetMarker(owner));

				self.World.AddFrameEndTask(w => w.Add(beacon));
			}
		}

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			self.World.OrderGenerator = new SelectNukePowerTarget(order, manager, info, MouseButton.Left);
		}
	}

	public sealed class Ra2NukeLaunch : IProjectile, ISpatiallyPartitionable
	{
		readonly Player firedBy;
		readonly Animation anim;
		readonly WeaponInfo weapon;
		readonly string weaponPalette;
		readonly string upSequence;
		readonly string downSequence;
		readonly WPos launchPos;
		readonly WPos targetPos;
		readonly string trailImage;
		readonly string[] trailSequences;
		readonly string trailPalette;
		readonly int trailInterval;
		readonly WVec trailUpOffset;
		readonly WVec trailDownOffset;

		Ra2NuclearMotion motion;
		WPos pos;
		int ticks;
		int trailTicks;
		int launchDelay;
		bool isLaunched;
		bool isDescending;
		bool detonated;

		public int TotalFlightTicks { get; }
		public Player FiredBy => firedBy;
		public WPos TargetPosition => targetPos;
		public bool Detonated => detonated;

		public Ra2NukeLaunch(
			Player firedBy, string image, WeaponInfo weapon, string weaponPalette, string upSequence, string downSequence,
			WPos launchPos, WPos targetPos, int launchDelay, bool skipAscent,
			string trailImage, string[] trailSequences, string trailPalette, bool trailUsePlayerPalette, int trailDelay, int trailInterval,
			WVec trailUpOffset = default, WVec trailDownOffset = default)
		{
			this.firedBy = firedBy;
			this.weapon = weapon;
			this.weaponPalette = weaponPalette;
			this.upSequence = upSequence;
			this.downSequence = downSequence;
			this.launchPos = launchPos;
			this.targetPos = targetPos;
			this.launchDelay = launchDelay;
			isDescending = skipAscent;
			this.trailImage = trailImage;
			this.trailSequences = trailSequences;
			this.trailPalette = trailUsePlayerPalette ? trailPalette + firedBy.InternalName : trailPalette;
			this.trailInterval = trailInterval;
			trailTicks = trailDelay;
			this.trailUpOffset = trailUpOffset;
			this.trailDownOffset = trailDownOffset;

			var (ascentFrames, descentFrames) = Ra2NuclearMotion.FlightFrames;
			TotalFlightTicks = launchDelay + (skipAscent ? descentFrames : ascentFrames + descentFrames);

			if (!string.IsNullOrEmpty(image))
				anim = new Animation(firedBy.World, image);

			motion = skipAscent
				? new Ra2NuclearMotion(0, 0, Ra2NuclearMotion.TransitionAltitude, descending: true)
				: new Ra2NuclearMotion(0, 0, 0, descending: false);

			pos = CurrentWorldPos();
		}

		static int LeptonZToWorldZ(int z) => (int)((long)Math.Max(0, z) * 724 / 104);

		WPos CurrentWorldPos()
		{
			var anchor = isDescending ? targetPos : launchPos;
			return anchor + new WVec(0, 0, LeptonZToWorldZ(motion.Z));
		}

		public void Tick(World world)
		{
			if (launchDelay-- > 0)
				return;

			if (!isLaunched)
			{
				if (weapon.Report != null && weapon.Report.Length > 0)
					Game.Sound.Play(SoundType.World, weapon.Report, world, pos);

				if (anim != null)
				{
					anim.PlayRepeating(isDescending ? downSequence : upSequence);
					world.ScreenMap.Add(this, pos, anim.Image);
				}

				isLaunched = true;
			}

			anim?.Tick();

			var phaseDone = motion.Tick();
			pos = CurrentWorldPos();

			if (!string.IsNullOrEmpty(trailImage) && --trailTicks < 0)
			{
				var trailPos = pos + (isDescending ? trailDownOffset : trailUpOffset);
				world.AddFrameEndTask(w => w.Add(new SpriteEffect(trailPos, w, trailImage, trailSequences.Random(world.SharedRandom), trailPalette)));
				trailTicks = trailInterval;
			}

			if (phaseDone)
			{
				if (!isDescending)
				{
					// RA2: GiantNukeUp detonates NukeMaker at Z > 20000 and spawns GiantNukeDown at Z = target + 20000.
					isDescending = true;
					motion = new Ra2NuclearMotion(0, 0, Ra2NuclearMotion.TransitionAltitude, descending: true);
					pos = CurrentWorldPos();
					anim?.PlayRepeating(downSequence);
				}
				else
				{
					pos = targetPos;
					Explode(world);
				}
			}

			if (anim != null && !detonated)
				world.ScreenMap.Update(this, pos, anim.Image);

			ticks++;
		}

		void Explode(World world)
		{
			world.AddFrameEndTask(w => { w.Remove(this); w.ScreenMap.Remove(this); });

			if (detonated)
				return;

			var target = Target.FromPos(targetPos);
			var warheadArgs = new WarheadArgs
			{
				Weapon = weapon,
				Source = target.CenterPosition,
				SourceActor = firedBy.PlayerActor,
				WeaponTarget = target
			};

			weapon.Impact(target, warheadArgs);
			detonated = true;
		}

		public IEnumerable<IRenderable> Render(WorldRenderer wr)
		{
			if (!isLaunched || anim == null)
				return Enumerable.Empty<IRenderable>();

			return anim.Render(pos, wr.Palette(weaponPalette));
		}

		public float FractionComplete => TotalFlightTicks > 0 ? Math.Min(1f, ticks * 1f / TotalFlightTicks) : 1f;
	}
}
