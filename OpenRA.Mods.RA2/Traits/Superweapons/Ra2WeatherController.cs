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
using OpenRA.Mods.RA2.Warheads;
using OpenRA.Effects;
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Effects;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public sealed class Ra2WeatherControllerInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new Ra2WeatherController(init.Self.World);
	}

	public sealed class Ra2WeatherController : ITick
	{
		readonly World world;
		readonly Dictionary<Ra2WeatherStorm.Cloud, Ra2SuperweaponAnimation> clouds = new();
		Ra2WeatherStorm storm;
		Ra2SuperweaponRandom random;
		Player owner;
		WeaponInfo weapon;
		string paletteEffect;
		string cloudSound;

		public long WarningStartedAt { get; private set; } = -1;
		public long StormStartedAt { get; private set; } = -1;
		public Player ActiveOwner => owner;
		public CPos? ActiveTargetCell { get; private set; }
		public bool IsStormActive => ActiveTargetCell.HasValue;

		public Ra2WeatherController(World world) { this.world = world; }

		public void Launch(Player player, WeaponInfo lightning, WPos target, string palette, string sound)
		{
			owner = player;
			weapon = lightning;
			paletteEffect = palette;
			cloudSound = sound;
			if (storm == null)
			{
				random = new Ra2SuperweaponRandom(unchecked((uint)world.SharedRandom.Next()));
				storm = new Ra2WeatherStorm(random,
					(x, y) => world.Map.Contains(new CPos(x, y)),
					c => clouds[c].Frame, Spawn, Strike, () => Palette(true), () => Palette(false),
					() => WarningStartedAt = Game.RunTime);
			}
			var p = Rocketeer.FromWorld(target);
			ActiveTargetCell = new CPos(p.X / 256, p.Y / 256);
			storm.Launch(p.X / 256, p.Y / 256);
		}

		WPos Position(Ra2WeatherStorm.Cloud cloud, bool elevated)
		{
			var cell = new CPos(cloud.X, cloud.Y);
			var z = Rocketeer.FromWorld(world.Map.CenterOfCell(cell)).Z;
			if ((JumpjetBridgeMap.For(world).Flags(cell) & 0x100) != 0) z += 416;
			return Rocketeer.ToWorld(new JumpjetPosition(cloud.X * 256 + 128, cloud.Y * 256 + 128, z + (elevated ? 1285 : 0)));
		}

		void Spawn(Ra2WeatherStorm.Cloud cloud)
		{
			var animation = new Ra2SuperweaponAnimation(world, Position(cloud, true),
				"weathercloudnative" + (cloud.Variant + 1), "player" + owner.InternalName, cloud.FrameCount, 2);
			clouds.Add(cloud, animation);
			var sound = cloudSound;
			cloudSound = null;
			world.AddFrameEndTask(w =>
			{
				w.Add(animation);
				var localPlayer = w.LocalPlayer;
				if (sound != null && localPlayer != null && !localPlayer.Spectating && owner.IsAlliedWith(localPlayer))
					Game.Sound.Play(SoundType.UI, sound);
			});
		}

		void Strike(Ra2WeatherStorm.Cloud cloud)
		{
			var position = Position(cloud, false);
			var variant = (int)(random.Next() % 3) + 1;
			var bolt = new Ra2SuperweaponAnimation(world, Position(cloud, true), "weatherbolt" + variant, "effect", 3, 1);
			world.AddFrameEndTask(w => w.Add(bolt));
			// LightningSounds contains one event; the native event-selection draw still advances RNG.
			random.Next();
			var cell = new CPos(cloud.X, cloud.Y);
			var water = world.Map.GetTerrainInfo(cell).Type == "Water" && (JumpjetBridgeMap.For(world).Flags(cell) & 0x100) == 0;
			if (water)
				world.AddFrameEndTask(w => w.Add(new SpriteEffect(position, w, "explosion", "huge_watersplash", "effect")));
			else
			{
				var impact = new Ra2SuperweaponAnimation(world, position, "weatherboltexplosion", "effect", 31, 1);
				world.AddFrameEndTask(w => w.Add(impact));
				Ra2ImpactSmudgeWarhead.DelayLightningSmudge(world, position);
			}
			var sounds = new[] { "sweastra.wav", "sweastrb.wav", "sweastrc.wav", "sweastrd.wav" };
			Game.Sound.Play(SoundType.World, sounds[world.LocalRandom.Next(sounds.Length)], position);
			var target = Target.FromPos(position);
			weapon.Impact(target, new WarheadArgs { SourceActor = owner.PlayerActor, Weapon = weapon,
				Source = position, WeaponTarget = target });
		}

		void Palette(bool enabled)
		{
			if (enabled)
				StormStartedAt = Game.RunTime;
			else
				ActiveTargetCell = null;

			foreach (var p in world.WorldActor.TraitsImplementing<WeatherPaletteEffect>().Where(p => p.Info.Type == paletteEffect))
				p.Enable(enabled ? int.MaxValue : 0);
		}

		void ITick.Tick(Actor self)
		{
			storm?.Tick(world.WorldTick);
			foreach (var cloud in clouds.Where(c => c.Value.Done).Select(c => c.Key).ToArray()) clouds.Remove(cloud);
		}
	}

	public sealed class Ra2SuperweaponAnimation : IEffect
	{
		readonly Animation animation;
		readonly WPos position;
		readonly string palette;
		readonly int frames, interval;
		int lastAdvance;
		public int Frame { get; private set; }
		public bool Done { get; private set; }

		public Ra2SuperweaponAnimation(World world, WPos position, string sequence, string palette, int frames, int interval)
		{
			this.position = position;
			this.palette = palette;
			this.frames = frames;
			this.interval = interval;
			lastAdvance = world.WorldTick;
			animation = new Animation(world, "explosion");
			animation.PlayFetchIndex(sequence, () => Math.Min(Frame, frames - 1));
		}

		public void Tick(World world)
		{
			if (world.WorldTick - lastAdvance >= interval)
			{
				Frame++;
				lastAdvance = world.WorldTick;
			}
			if (Frame >= frames)
			{
				Done = true;
				world.AddFrameEndTask(w => w.Remove(this));
			}
			else animation.Tick();
		}

		public IEnumerable<IRenderable> Render(WorldRenderer wr) => Done || wr.World.FogObscures(position)
			? SpriteRenderable.None : animation.Render(position, wr.Palette(palette));
	}
}
