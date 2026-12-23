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
using OpenRA.Mods.RA2.Traits.Render;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("RA2 1.006 heavy surface ship sinking (" +
		"ShipSinkingWeight=3.0, SinkingSound=GenLargeWaterDie): sinks at -5 leptons/tick (-20 WDist/tick) down to -400 leptons (80 ticks) " +
		"spawning Wake animations every 4 ticks at +-170 leptons (+-680 WDist) on the water surface.")]
	public sealed class Ra2ShipSinkingInfo : TraitInfo, IRulesetLoaded
	{
		[Desc("Voxel hull body name to render while sinking (defaults to active WithRa2VoxelUnit Body or actor name).")]
		public readonly string Body = null;

		[Desc("Sinking sound from RA2 1.006 sound.ini [GenLargeWaterDie] -> gnavsina.wav.")]
		public readonly string SinkingSound = "gnavsina.wav";

		[Desc("Sink rate in WDist per tick (RA2 1.006: -5 leptons/tick = -20 WDist/tick).")]
		public readonly int SinkRate = 20;

		[Desc("Maximum sink depth in WDist before hull disappears (RA2 1.006: -400 leptons = -1600 WDist = 80 ticks).")]
		public readonly int MaxSinkDepth = 1600;

		[Desc("Wake sprite image spawned every 4 ticks on water surface (RA2 1.006 Rules.Wake).")]
		public readonly string WakeImage = "wake";

		public readonly string WakeSequence = "idle";

		public readonly string WakePalette = "effect50alpha";

		[WeaponReference]
		[Desc("Fallback explosion weapon used if this ship somehow dies off water (e.g. Chronoshifted onto land).")]
		public readonly string LandExplosionWeapon = "UnitExplode";

		public WeaponInfo LandExplosionWeaponInfo { get; private set; }

		public void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			if (!string.IsNullOrEmpty(LandExplosionWeapon) && rules.Weapons.TryGetValue(LandExplosionWeapon.ToLowerInvariant(), out var weapon))
				LandExplosionWeaponInfo = weapon;
		}

		public override object Create(ActorInitializer init) => new Ra2ShipSinking(init.Self, this);
	}

	public sealed class Ra2ShipSinking : INotifyKilled
	{
		readonly Ra2ShipSinkingInfo info;

		public Ra2ShipSinking(Actor self, Ra2ShipSinkingInfo info)
		{
			this.info = info;
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			if (!self.IsInWorld)
				return;

			var map = self.World.Map;
			var pos = self.CenterPosition;
			var cell = map.CellContaining(pos);
			var onWater = map.Contains(cell) && map.GetTerrainInfo(cell).Type == "Water";

			if (!onWater)
			{
				if (info.LandExplosionWeaponInfo != null)
				{
					var args = new WarheadArgs
					{
						Weapon = info.LandExplosionWeaponInfo,
						Source = pos,
						SourceActor = self,
						WeaponTarget = Target.FromPos(pos)
					};
					info.LandExplosionWeaponInfo.Impact(Target.FromPos(pos), args);
				}

				return;
			}

			var bodyName = ResolveActiveBody(self);
			var facing = self.TraitOrDefault<IFacing>()?.Facing ?? WAngle.Zero;
			var initialRoll = self.TraitOrDefault<Ra2SquidParasiteVictim>()?.CurrentRoll ?? WAngle.Zero;
			var owner = self.EffectiveOwner != null && self.EffectiveOwner.Disguised ? self.EffectiveOwner.Owner : self.Owner;
			var waterZ = pos.Z - map.DistanceAboveTerrain(pos).Length;
			var surfacePos = new WPos(pos.X, pos.Y, waterZ);

			if (!string.IsNullOrEmpty(info.SinkingSound))
				Game.Sound.Play(SoundType.World, info.SinkingSound, surfacePos);

			var rollDir = (self.ActorID & 1) == 0 ? 1 : -1;
			self.World.AddFrameEndTask(w => w.Add(new Ra2SinkingShipEffect(
				w, info, bodyName, surfacePos, facing, initialRoll, rollDir, "player" + owner.InternalName)));
		}

		string ResolveActiveBody(Actor self)
		{
			if (!string.IsNullOrEmpty(info.Body))
				return info.Body;

			foreach (var v in self.TraitsImplementing<WithRa2VoxelUnit>())
				if (!v.IsTraitDisabled)
					return v.Info.ResolveBodyName(self.Info);

			return self.Info.Name.ToLowerInvariant();
		}
	}

	sealed class Ra2SinkingShipEffect : IEffect
	{
		readonly Ra2ShipSinkingInfo info;
		readonly Ra2VoxelRendererWorld voxelWorld;
		readonly string bodyName;
		readonly WPos surfacePos;
		readonly WAngle facing;
		readonly WAngle initialRoll;
		readonly int rollDir;
		readonly string paletteName;
		readonly bool hasWake;

		int sinkDepth;
		int tick;

		public Ra2SinkingShipEffect(
			World world,
			Ra2ShipSinkingInfo info,
			string bodyName,
			WPos surfacePos,
			WAngle facing,
			WAngle initialRoll,
			int rollDir,
			string paletteName)
		{
			this.info = info;
			this.bodyName = bodyName;
			this.surfacePos = surfacePos;
			this.facing = facing;
			this.initialRoll = initialRoll;
			this.rollDir = rollDir;
			this.paletteName = paletteName;
			voxelWorld = world.WorldActor.TraitOrDefault<Ra2VoxelRendererWorld>();
			hasWake = !string.IsNullOrEmpty(info.WakeImage)
				&& world.Map.Sequences.Images.Contains(info.WakeImage)
				&& world.Map.Sequences.HasSequence(info.WakeImage, info.WakeSequence);
		}

		public void Tick(World world)
		{
			sinkDepth += info.SinkRate;
			if (sinkDepth >= info.MaxSinkDepth)
			{
				world.AddFrameEndTask(w => w.Remove(this));
				return;
			}

			// every 4 ticks spawn Rules->Wake at random +-170 leptons (+-680 WDist) on water surface.
			if (hasWake && (tick & 3) == 0)
			{
				var rx = world.LocalRandom.Next(-680, 681);
				var ry = world.LocalRandom.Next(-680, 681);
				var wakePos = new WPos(surfacePos.X + rx, surfacePos.Y + ry, surfacePos.Z);
				world.AddFrameEndTask(w => w.Add(new SpriteEffect(wakePos, w, info.WakeImage, info.WakeSequence, info.WakePalette)));
			}

			tick++;
		}

		public IEnumerable<IRenderable> Render(WorldRenderer wr)
		{
			if (voxelWorld == null || wr.World.FogObscures(surfacePos))
				yield break;

			var progress = Math.Clamp((float)sinkDepth / Math.Max(1, info.MaxSinkDepth), 0f, 1f);
			var pitchAngle = new WAngle((int)(progress * 96) & 1023);
			var rollAngle = new WAngle((initialRoll.Angle + (int)(progress * 64 * rollDir)) & 1023);
			var sprite = voxelWorld.GetSprite(bodyName, 0, facing, 32, 0, false, pitchAngle, rollAngle);
			if (sprite == null || sprite.Bounds.IsEmpty)
				yield break;

			// Submerge smoothly downward beneath the water plane while fading out cleanly as it reaches -400 leptons.
			var drawPos = new WPos(surfacePos.X, surfacePos.Y, surfacePos.Z - (sinkDepth / 4));
			var alpha = Math.Clamp(1f - progress * progress, 0f, 1f);
			var palette = wr.Palette(paletteName);
			yield return new SpriteRenderable(sprite, drawPos, WVec.Zero, -512, palette, 1f, alpha, float3.Ones, TintModifiers.None, false);
		}
	}
}
