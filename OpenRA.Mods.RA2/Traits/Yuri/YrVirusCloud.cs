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
using OpenRA.Effects;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Yuri's Revenge Virus sniper death reaction: swells and bursts into a lingering toxic poison cloud that infects nearby non-immune infantry.")]
	public class YrVirusVictimInfo : ConditionalTraitInfo
	{
		[Desc("Damage types that trigger the toxic Virus death burst and poison cloud.")]
		public readonly BitSet<DamageType> DeathTypes = new("VirusDeath");

		[Desc("Image containing the swelling/bursting death animation.")]
		public readonly string DeathEffectImage = "yr-effects";

		[SequenceReference(nameof(DeathEffectImage), allowNullImage: true)]
		public readonly string DeathEffectSequence = "virus-death";

		[Desc("Sounds played when the infected victim bursts.")]
		public readonly string[] DeathSounds = { "gvirexpa.wav", "gvirexpb.wav" };

		[Desc("Image containing the lingering green poison cloud sprite.")]
		public readonly string CloudImage = "yr-effects";

		[SequenceReference(nameof(CloudImage), allowNullImage: true)]
		public readonly string CloudSequence = "virus-cloud";

		[PaletteReference]
		public readonly string EffectPalette = "effect";

		[Desc("Lifetime (in ticks) of the lingering poison cloud.")]
		public readonly int CloudDuration = 180;

		[Desc("Interval (in ticks) between poison damage pulses.")]
		public readonly int CloudInterval = 15;

		[Desc("Damage radius of the poison cloud.")]
		public readonly WDist CloudRadius = new(1536);

		[Desc("Poison damage dealt per pulse to susceptible infantry inside the cloud.")]
		public readonly int CloudDamage = 25;

		[Desc("TargetType marking infantry immune to Virus poison clouds (e.g. Virus herself).")]
		public readonly string ImmuneTargetType = "PoisonImmune";

		public override object Create(ActorInitializer init) => new YrVirusVictim(this);
	}

	public class YrVirusVictim : ConditionalTrait<YrVirusVictimInfo>, INotifyKilled
	{
		public YrVirusVictim(YrVirusVictimInfo info)
			: base(info)
		{
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			if (IsTraitDisabled || !e.Damage.DamageTypes.Overlaps(Info.DeathTypes))
				return;

			var world = self.World;
			var pos = self.CenterPosition;
			var attacker = e.Attacker != null && !e.Attacker.Disposed ? e.Attacker : world.WorldActor;

			if (Info.DeathSounds.Length > 0)
				Game.Sound.Play(SoundType.World, Info.DeathSounds, world, pos);

			if (!string.IsNullOrEmpty(Info.DeathEffectImage) && !string.IsNullOrEmpty(Info.DeathEffectSequence))
				world.AddFrameEndTask(w => w.Add(new SpriteEffect(pos, w, Info.DeathEffectImage, Info.DeathEffectSequence, Info.EffectPalette)));

			if (Info.CloudDuration > 0 && Info.CloudDamage > 0)
				world.AddFrameEndTask(w => w.Add(new YrPoisonCloudEffect(w, pos, attacker, Info)));
		}
	}

	public sealed class YrPoisonCloudEffect : IEffect, ISync
	{
		static readonly WVec[] PuffOffsets =
		{
			new(0, 0, 128),
			new(-280, 180, 160),
			new(260, -160, 160)
		};

		readonly World world;
		readonly WPos pos;
		readonly Actor attacker;
		readonly YrVirusVictimInfo info;
		readonly Animation[] animations;

		[Sync]
		int remainingTicks;

		[Sync]
		int pulseCooldown;

		public YrPoisonCloudEffect(World world, WPos pos, Actor attacker, YrVirusVictimInfo info)
		{
			this.world = world;
			this.pos = pos;
			this.attacker = attacker;
			this.info = info;
			remainingTicks = info.CloudDuration;
			pulseCooldown = Math.Max(1, info.CloudInterval);

			if (!string.IsNullOrEmpty(info.CloudImage) && !string.IsNullOrEmpty(info.CloudSequence))
			{
				animations = new Animation[PuffOffsets.Length];
				for (var i = 0; i < PuffOffsets.Length; i++)
				{
					var anim = new Animation(world, info.CloudImage);
					anim.PlayRepeating(info.CloudSequence);
					animations[i] = anim;
				}
			}
		}

		void IEffect.Tick(World world)
		{
			if (animations != null)
			{
				for (var i = 0; i < animations.Length; i++)
					animations[i].Tick();
			}

			if (--remainingTicks <= 0)
			{
				world.AddFrameEndTask(w => w.Remove(this));
				return;
			}

			if (--pulseCooldown > 0)
				return;

			pulseCooldown = Math.Max(1, info.CloudInterval);
			ApplyPoisonPulse();
		}

		void ApplyPoisonPulse()
		{
			var source = attacker != null && !attacker.Disposed ? attacker : world.WorldActor;
			var damage = new Damage(info.CloudDamage, info.DeathTypes);

			foreach (var actor in world.FindActorsInCircle(pos, info.CloudRadius))
			{
				if (actor.IsDead || !actor.IsInWorld)
					continue;

				var targetTypes = actor.GetEnabledTargetTypes();
				if (!targetTypes.Contains("Infantry"))
					continue;

				if (!string.IsNullOrEmpty(info.ImmuneTargetType) && targetTypes.Contains(info.ImmuneTargetType))
					continue;

				actor.InflictDamage(source, damage);
			}
		}

		IEnumerable<IRenderable> IEffect.Render(WorldRenderer wr)
		{
			if (animations == null || world.FogObscures(pos))
				yield break;

			var palette = wr.Palette(info.EffectPalette);
			for (var i = 0; i < animations.Length; i++)
			{
				foreach (var r in animations[i].Render(pos + PuffOffsets[i], palette))
					yield return r;
			}
		}
	}
}
