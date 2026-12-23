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
using System.Reflection;
using System.Runtime.CompilerServices;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Mods.RA2.Warheads;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public sealed class Ra2RadiationLightInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new Ra2RadiationLight(init.World);
	}

	// RA2 1.006: RadSite, cell lighting. Visual state only.
	public sealed class Ra2RadiationLight : ITick, IWorldLoaded
	{
		sealed class Site
		{
			public CPos Center;
			public int Radius, Initial, Remaining, LastUpdate, Intensity, Green;
		}

		readonly World world;
		readonly List<Site> sites = new();
		readonly HashSet<CPos> litCells = new();
		readonly Dictionary<CPos, (int Intensity, int Green)> field = new();

		static bool jitWarmed;

		static void PrepareType(Type type)
		{
			const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
			foreach (var method in type.GetMethods(Flags))
			{
				if (method.IsAbstract || method.IsGenericMethod || method.ContainsGenericParameters)
					continue;

				RuntimeHelpers.PrepareMethod(method.MethodHandle);
			}

			foreach (var ctor in type.GetConstructors(Flags))
			{
				if (ctor.ContainsGenericParameters)
					continue;

				RuntimeHelpers.PrepareMethod(ctor.MethodHandle);
			}

			foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
			{
				if (!nested.ContainsGenericParameters)
					PrepareType(nested);
			}
		}

		static void WarmupNuclearJit()
		{
			if (jitWarmed)
				return;

			jitWarmed = true;

			Type[] hotTypes =
			{
				typeof(Ra2NuclearPayloadWarhead),
				typeof(Ra2NuclearExplosionWarhead),
				typeof(Ra2AreaDamageWarhead),
				typeof(Ra2SuperweaponRules),
				typeof(Ra2SuperweaponTargets),
				typeof(Ra2ImpactSmudgeWarhead),
				typeof(Ra2NuclearRadiation),
				typeof(Ra2RadiationMath),
				typeof(Ra2RadiationLight),
				typeof(RA2DeathDebris),
				typeof(RA2Debris),
				typeof(Ra2SuperweaponAnimation),
				typeof(TerrainLighting),
				typeof(TerrainSpriteLayer),
				typeof(Explodes),
				typeof(OpenRA.Mods.Common.Traits.Sound.DeathSounds),
				typeof(CreateEffectWarhead),
				typeof(SpreadDamageWarhead),
				typeof(DestroyResourceWarhead),
				typeof(ShakeScreenWarhead),
				typeof(FlashPaletteEffectWarhead),
				typeof(Health),
				typeof(Actor)
			};

			foreach (var type in hotTypes)
				PrepareType(type);
		}

		public Ra2RadiationLight(World world) { this.world = world; }

		void IWorldLoaded.WorldLoaded(World w, WorldRenderer wr)
		{
			if (w.Type == WorldType.Shellmap || w.Type == WorldType.Editor)
				return;

			WarmupNuclearJit();

			var toPreload = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
			{
				"snukexpl.wav",
				"snukintr.wav",
				"snuklaun.wav",
				"snukread.wav"
			};

			foreach (var weapon in w.Map.Rules.Weapons.Values)
			{
				if (weapon.Report != null)
					foreach (var report in weapon.Report)
						if (!string.IsNullOrEmpty(report) && (report.StartsWith("snuk", StringComparison.OrdinalIgnoreCase) || report.StartsWith("gexp", StringComparison.OrdinalIgnoreCase)))
							toPreload.Add(report);

				if (weapon.Warheads != null)
				{
					foreach (var warhead in weapon.Warheads)
					{
						if (warhead is CreateEffectWarhead effect && effect.ImpactSounds != null)
						{
							foreach (var s in effect.ImpactSounds)
								if (!string.IsNullOrEmpty(s) && (s.StartsWith("snuk", StringComparison.OrdinalIgnoreCase) || s.StartsWith("gexp", StringComparison.OrdinalIgnoreCase)))
									toPreload.Add(s);
						}
					}
				}
			}

			foreach (var voice in w.Map.Rules.Voices.Values)
			{
				if (!voice.Voices.TryGetValue("Die", out var dieClips) || dieClips == null)
					continue;

				var disablePrefix = voice.DisablePrefixes.Contains("Die");
				var disableVariant = voice.DisableVariants.Contains("Die");
				var variant = disableVariant ? "" : voice.DefaultVariant;

				if (disablePrefix || voice.Prefixes.Count == 0)
				{
					var prefix = disablePrefix ? "" : voice.DefaultPrefix;
					foreach (var clip in dieClips)
						toPreload.Add(prefix + clip + variant);
				}
				else
				{
					foreach (var prefixList in voice.Prefixes.Values)
						foreach (var prefix in prefixList)
							foreach (var clip in dieClips)
								toPreload.Add(prefix + clip + variant);
				}
			}

			foreach (var sound in toPreload)
				Game.Sound.Preload(sound);
		}

		public void Add(WPos pos, int level, int radius)
		{
			var center = world.Map.CellContaining(pos);
			var site = sites.FirstOrDefault(s => s.Center == center);
			if (site == null)
			{
				site = new Site { Center = center, Radius = radius };
				sites.Add(site);
			}

			site.Initial = site.Remaining = site.Remaining + level;
			site.Intensity = (int)Math.Min(2000, site.Initial * .1);
			site.Green = 1000;
			site.LastUpdate = world.WorldTick;
			Update();
		}

		void ITick.Tick(Actor self)
		{
			var changed = false;
			for (var i = sites.Count - 1; i >= 0; i--)
			{
				var site = sites[i];
				site.Remaining--;
				if (site.Remaining <= 0)
				{
					sites.RemoveAt(i);
					changed = true;
				}
				else if (world.WorldTick - site.LastUpdate >= 90)
				{
					site.Intensity -= (int)Math.Min(2000, site.Initial * .1) / Math.Max(1, site.Initial / 90);
					site.Green = 1000 * site.Remaining / site.Initial;
					site.LastUpdate = world.WorldTick;
					changed = true;
				}
			}

			if (changed)
				Update();
		}

		public static (int Intensity, int Green) Contribution(int intensity, int green, int radius, int distance)
		{
			if (distance > radius)
				return (0, 0);

			var falloff = (radius - distance) * 1000 / radius;
			return (intensity * falloff / 1000, green * falloff / 1000);
		}

		void Update()
		{
			field.Clear();
			foreach (var site in sites)
			{
				var range = site.Radius / 256 + 1;
				for (var x = -range; x <= range; x++)
					for (var y = -range; y <= range; y++)
					{
						var cell = site.Center + new CVec(x, y);
						if (!world.Map.Contains(cell)) continue;
						var distance = (int)JumpjetMath.Sqrt((double)x * x * 65536 + (double)y * y * 65536);
						var amount = Contribution(site.Intensity, site.Green, site.Radius, distance);
						if (amount == (0, 0)) continue;
						field.TryGetValue(cell, out var old);
						field[cell] = (old.Intensity + amount.Intensity, old.Green + amount.Green);
					}
			}

			world.WorldActor.Trait<TerrainLighting>().SetPaletteLights(field, litCells);
		}
	}
}
