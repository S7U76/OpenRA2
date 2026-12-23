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
using System.Globalization;
using System.IO;
using System.Linq;
using OpenRA.Effects;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.Render
{
	[Desc("Exact RA2 building damage fire & smoke (BuildingClass::AI, StartDamageFires, Limbo, TechnoClass smoke.")]
	public sealed class WithRA2DamageFireInfo : TraitInfo, Requires<RenderSpritesInfo>
	{
		[Desc("Fire sprite images (rules.ini DamageFireTypes=FIRE01,FIRE02,FIRE03 -> largefire, mediumfire, smallfire).")]
		public readonly string[] FireImages = { "largefire", "mediumfire", "smallfire" };

		[Desc("Fire animation sequence name.")]
		public readonly string FireSequence = "idle";

		[PaletteReference]
		public readonly string Palette = "effect";

		[Desc("Health percentage threshold for normal buildings (rules.ini ConditionYellow=50%).")]
		public readonly int ConditionYellowPercent = 50;

		[Desc("Health percentage threshold for CanBeOccupied buildings (rules.ini ConditionRed=25%).")]
		public readonly int ConditionRedPercent = 25;

		[Desc("Sort ZOffset added to fire sprites so painter's order also places them after the building.")]
		public readonly int ZOffset = 1024;

		[Desc("Extra depth margin in pixels beyond the building's front-most depth plane.")]
		public readonly int DepthMarginPx = 16;

		public override object Create(ActorInitializer init) => new WithRA2DamageFire(init.Self, this);
	}

	public sealed class WithRA2DamageFire : INotifyCreated, ITick, IRender, INotifyKilled, INotifyRemovedFromWorld
	{
		sealed class BuildingRulesSmokeData
		{
			public bool CanBeOccupied;
			public bool HasBigSmoke;
			public bool HasSmallSmoke;
			public bool HasSmokeOffset;
			public int OffsetX;
			public int OffsetY;
			public int OffsetZ;
		}

		sealed class ActiveFire
		{
			public readonly Animation Anim;
			public readonly WPos RenderPos;

			public ActiveFire(Animation anim, WPos renderPos)
			{
				Anim = anim;
				RenderPos = renderPos;
			}
		}

		static readonly object IniCacheLock = new();
		static Dictionary<string, int2[]> cachedArtFireOffsets;
		static Dictionary<string, BuildingRulesSmokeData> cachedRulesSmokeData;

		readonly WithRA2DamageFireInfo info;
		readonly List<ActiveFire> activeFires = new();

		IHealth health;
		BuildingInfo buildingInfo;
		WithSpriteBody spriteBody;
		int2[] fireOffsets = Array.Empty<int2>();
		BuildingRulesSmokeData rulesData;
		int fireThreshold;
		bool canSmoke;
		bool isBurning;
		bool isSmoking;
		int smokeTickCooldown;

		public WithRA2DamageFire(Actor self, WithRA2DamageFireInfo info)
		{
			this.info = info;
		}

		void INotifyCreated.Created(Actor self)
		{
			health = self.TraitOrDefault<IHealth>();
			buildingInfo = self.Info.TraitInfoOrDefault<BuildingInfo>();
			var spriteBodies = self.TraitsImplementing<WithSpriteBody>();
			spriteBody = spriteBodies.FirstOrDefault(b => b.Info.Name == "body") ?? spriteBodies.FirstOrDefault();

			EnsureIniDataLoaded(self.World.Map);

			var actorKey = self.Info.Name;
			var imageKey = self.TraitOrDefault<RenderSprites>()?.GetImage(self);

			if (cachedArtFireOffsets != null)
			{
				if (cachedArtFireOffsets.TryGetValue(actorKey, out var offsets) && offsets.Length > 0)
					fireOffsets = offsets;
				else if (!string.IsNullOrEmpty(imageKey) && cachedArtFireOffsets.TryGetValue(imageKey, out offsets) && offsets.Length > 0)
					fireOffsets = offsets;
			}

			if (cachedRulesSmokeData != null)
			{
				if (!cachedRulesSmokeData.TryGetValue(actorKey, out rulesData) && !string.IsNullOrEmpty(imageKey))
					cachedRulesSmokeData.TryGetValue(imageKey, out rulesData);
			}

			// Exact RA2:
			// CanBeOccupied buildings burn at <= ConditionRed (25%); regular buildings burn at <= ConditionYellow (50%).
			var canBeOccupied = (rulesData != null && rulesData.CanBeOccupied)
				|| self.Info.TraitInfos<TraitInfo>().Any(t => t.GetType().Name.Contains("Garrison", StringComparison.Ordinal));
			fireThreshold = canBeOccupied ? info.ConditionRedPercent : info.ConditionYellowPercent;
			canSmoke = rulesData != null && (rulesData.HasBigSmoke || rulesData.HasSmallSmoke);
		}

		void ITick.Tick(Actor self)
		{
			if (!self.IsInWorld || health == null || health.IsDead || health.MaxHP <= 0)
			{
				if (isBurning)
					StopDamageFires();
				isSmoking = false;
				return;
			}

			var hp100 = (long)health.HP * 100L;
			var shouldBurn = hp100 <= (long)health.MaxHP * fireThreshold;

			if (shouldBurn != isBurning)
			{
				if (shouldBurn)
					StartDamageFires(self);
				else
					StopDamageFires();
			}

			if (isBurning)
			{
				for (var i = 0; i < activeFires.Count; i++)
					activeFires[i].Anim.Tick();
			}

			// Exact RA2:
			// TechnoClass spawns its DamageParticleSystems smoke (SmallGreySSys / BigGreySmokeSys) at <= ConditionYellow (50%).
			var shouldSmoke = canSmoke && hp100 <= (long)health.MaxHP * info.ConditionYellowPercent;

			if (!shouldSmoke)
			{
				isSmoking = false;
				return;
			}

			if (!isSmoking)
			{
				isSmoking = true;
				smokeTickCooldown = 0;
			}

			if (smokeTickCooldown > 0)
			{
				smokeTickCooldown--;
				return;
			}

			// rules.ini [BigGreySmokeSys]/[SmallGreySSys] SpawnFrames=10 at 15fps (~667ms = ~16 OpenRA 25fps ticks).
			smokeTickCooldown = 16;

			if (!self.World.FogObscures(self))
				SpawnDamageSmokePuff(self);
		}

		void StartDamageFires(Actor self)
		{
			activeFires.Clear();
			isBurning = true;

			// Classic RA2: if DamageFireTypes is empty or DamageFireOffset0 is unset, spawn nothing.
			if (fireOffsets.Length == 0 || info.FireImages.Length == 0)
				return;

			var world = self.World;
			var rng = world.LocalRandom;
			var grid = world.Map.Grid;
			var tileSize = grid.TileSize;
			var tileScale = grid.TileScale;

			// classic RA2 BuildingClass__virtual_42: Coord - (128, 128, 0) = top (north) vertex of top-left cell.
			// In OpenRA RectangularIsometric, north corner of a cell is CenterOfCell(cell) - (0, 724, 0).
			var topVertex = world.Map.CenterOfCell(self.Location) - new WVec(0, 724, 0);

			// Classic RA2: bottomY = (FoundationWidth + FoundationHeight) * 15.
			// Also clear OpenRA's building sequence Offset.Z (e.g. gaweap Offset.Z=70, cahosp Offset.Z=100) so the GPU depth
			// buffer never occludes the flame behind the building's isodepth.shp roof/facade.
			var dims = buildingInfo != null ? buildingInfo.Dimensions : new CVec(1, 1);
			var bottomY = (dims.X + dims.Y) * 15;
			var bodyOffsetZ = 0f;
			if (spriteBody?.DefaultAnimation?.Image != null)
				bodyOffsetZ = spriteBody.DefaultAnimation.Image.Offset.Z;
			var buildingFrontPx = (int)Math.Ceiling((dims.X + dims.Y) * 7.5f + bodyOffsetZ);
			var minClearDepthPx = Math.Max(bottomY, buildingFrontPx) + info.DepthMarginPx;

			// Classic RA2: pick starting index in DamageFireTypes ONCE, then cycle per offset.
			var fireIdx = rng.Next(info.FireImages.Length);

			for (var i = 0; i < fireOffsets.Length; i++)
			{
				var image = info.FireImages[fireIdx];
				fireIdx = (fireIdx + 1) % info.FireImages.Length;

				if (!world.Map.Sequences.HasSequence(image, info.FireSequence))
					continue;

				var anim = new Animation(world, image);
				anim.PlayRepeating(info.FireSequence);

				// Classic RA2: randomize starting frame across [0, frameCount - 1].
				var seq = anim.CurrentSequence;
				if (seq != null && seq.Length > 1)
				{
					var skip = rng.Next(seq.Length);
					var frameTick = seq.Tick > 0 ? seq.Tick : 67;
					for (var f = 0; f < skip; f++)
						anim.Tick(frameTick);
				}

				// Classic RA2: topVertex + Client_To_Coords(DamageFireOffset[i]).
				// In OpenRA Screen3DPosition(pos):
				//   ScreenX = TileSize.Width  * pos.X / TileScale
				//   ScreenY = TileSize.Height * (pos.Y - pos.Z) / TileScale
				//   DepthZ  = TileSize.Height * pos.Y / TileScale
				// Setting pos.Y from depthPx and pos.Z = topVertex.Z + (dY_depth - dY_screen) lands at the EXACT
				// screen pixel (topVertex + (px, py)) while placing GPU DepthZ strictly in front of the building!
				var px = fireOffsets[i].X;
				var py = fireOffsets[i].Y;
				var dX = (int)Math.Round(px * (double)tileScale / tileSize.Width);
				var dYScreen = (int)Math.Round(py * (double)tileScale / tileSize.Height);
				var depthPx = Math.Max(py, minClearDepthPx);
				var dYDepth = (int)Math.Round(depthPx * (double)tileScale / tileSize.Height);

				var firePos = new WPos(topVertex.X + dX, topVertex.Y + dYDepth, topVertex.Z + (dYDepth - dYScreen));
				activeFires.Add(new ActiveFire(anim, firePos));
			}
		}

		void StopDamageFires()
		{
			activeFires.Clear();
			isBurning = false;
		}

		void SpawnDamageSmokePuff(Actor self)
		{
			var world = self.World;
			var rng = world.LocalRandom;
			var smokeImage = rulesData.HasBigSmoke ? "largesmoke" : "smallsmoke";
			if (!world.Map.Sequences.HasSequence(smokeImage, "idle"))
				return;

			var grid = world.Map.Grid;
			var tileSize = grid.TileSize;
			var tileScale = grid.TileScale;
			var dims = buildingInfo != null ? buildingInfo.Dimensions : new CVec(1, 1);

			// Convert RA2 Coord + DamageSmokeOffset (leptons, relative to center of top-left cell) to exact OpenRA screen pixel + depth.
			var topLeftCenter = world.Map.CenterOfCell(self.Location);
			var topVertex = topLeftCenter - new WVec(0, 724, 0);

			int screenXRel;
			int screenYRel;
			if (rulesData.HasSmokeOffset)
			{
				// RA2 isometric projection: px = (lx - ly) * 30 / 256, py = (lx + ly) * 15 / 256 - lz * 12 / 256 (from topLeftCenter = topVertex + (0, 15))
				screenXRel = (int)Math.Round((rulesData.OffsetX - rulesData.OffsetY) * 30.0 / 256.0);
				screenYRel = 15 + (int)Math.Round((rulesData.OffsetX + rulesData.OffsetY) * 15.0 / 256.0 - rulesData.OffsetZ * 12.0 / 256.0);
			}
			else
			{
				screenXRel = (dims.X - dims.Y) * 15;
				screenYRel = (dims.X + dims.Y) * 7;
			}

			// Slight SpawnRadius jitter matching rules.ini SpawnRadius=5..10
			var radius = rulesData.HasBigSmoke ? 6 : 3;
			screenXRel += rng.Next(-radius, radius + 1);
			screenYRel += rng.Next(-radius / 2, radius / 2 + 1);

			var bottomY = (dims.X + dims.Y) * 15;
			var bodyOffsetZ = spriteBody?.DefaultAnimation?.Image?.Offset.Z ?? 0f;
			var buildingFrontPx = (int)Math.Ceiling((dims.X + dims.Y) * 7.5f + bodyOffsetZ);
			var depthPx = Math.Max(screenYRel, Math.Max(bottomY, buildingFrontPx)) + info.DepthMarginPx + 4;

			var dX = (int)Math.Round(screenXRel * (double)tileScale / tileSize.Width);
			var dYScreen = (int)Math.Round(screenYRel * (double)tileScale / tileSize.Height);
			var dYDepth = (int)Math.Round(depthPx * (double)tileScale / tileSize.Height);

			var spawnPos = new WPos(topVertex.X + dX, topVertex.Y + dYDepth, topVertex.Z + (dYDepth - dYScreen));
			world.AddFrameEndTask(w => w.Add(new RisingDamageSmokeEffect(w, spawnPos, smokeImage, info.Palette, info.ZOffset + 64)));
		}

		IEnumerable<IRenderable> IRender.Render(Actor self, WorldRenderer wr)
		{
			if (!isBurning || activeFires.Count == 0 || !self.IsInWorld || self.IsDead)
				yield break;

			var pal = wr.Palette(info.Palette);
			for (var i = 0; i < activeFires.Count; i++)
			{
				var fire = activeFires[i];
				var sprite = fire.Anim.Image;
				if (sprite == null)
					continue;

				yield return new SpriteRenderable(
					sprite, fire.RenderPos, WVec.Zero, info.ZOffset, pal, 1f, 1f, float3.Ones, TintModifiers.IgnoreWorldTint, false);
			}
		}

		IEnumerable<Rectangle> IRender.ScreenBounds(Actor self, WorldRenderer wr)
		{
			if (!isBurning || activeFires.Count == 0 || !self.IsInWorld || self.IsDead)
				yield break;

			for (var i = 0; i < activeFires.Count; i++)
			{
				var fire = activeFires[i];
				var sprite = fire.Anim.Image;
				if (sprite == null)
					continue;

				var pos = wr.Screen3DPxPosition(fire.RenderPos) - new float3((int)(0.5f * sprite.Size.X), (int)(0.5f * sprite.Size.Y), 0);
				yield return new Rectangle((int)(pos.X + sprite.Offset.X), (int)(pos.Y + sprite.Offset.Y), (int)sprite.Size.X, (int)sprite.Size.Y);
			}
		}

		// Exact RA2 BuildingClass::Limbo & Destroy:
		// Immediately extinguish and remove all fire animations when the building is destroyed, sold, or removed.
		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			StopDamageFires();
			isSmoking = false;
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			StopDamageFires();
			isSmoking = false;
		}

		static void EnsureIniDataLoaded(Map map)
		{
			if (cachedArtFireOffsets != null && cachedRulesSmokeData != null)
				return;

			lock (IniCacheLock)
			{
				if (cachedArtFireOffsets == null)
					cachedArtFireOffsets = LoadArtFireOffsets(map);
				if (cachedRulesSmokeData == null)
					cachedRulesSmokeData = LoadRulesSmokeData(map);
			}
		}

		static Dictionary<string, int2[]> LoadArtFireOffsets(Map map)
		{
			var result = new Dictionary<string, int2[]>(StringComparer.OrdinalIgnoreCase);
			if (!map.TryOpen("art.ini", out var stream))
				return result;

			var perSection = new Dictionary<string, Dictionary<int, int2>>(StringComparer.OrdinalIgnoreCase);
			string section = null;

			using (var reader = new StreamReader(stream))
			{
				string rawLine;
				while ((rawLine = reader.ReadLine()) != null)
				{
					var semi = rawLine.IndexOf(';');
					var line = (semi >= 0 ? rawLine.Substring(0, semi) : rawLine).Trim();
					if (line.Length == 0)
						continue;

					if (line[0] == '[')
					{
						var close = line.IndexOf(']');
						section = close > 1 ? line.Substring(1, close - 1).Trim() : null;
						continue;
					}

					if (section == null || !line.StartsWith("DamageFireOffset", StringComparison.OrdinalIgnoreCase))
						continue;

					var eq = line.IndexOf('=');
					if (eq <= 16)
						continue;

					var idxStr = line.Substring(16, eq - 16).Trim();
					if (!int.TryParse(idxStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx) || idx < 0 || idx >= 8)
						continue;

					var parts = line.Substring(eq + 1).Split(',');
					if (parts.Length < 2)
						continue;

					if (!int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var px) ||
						!int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var py))
						continue;

					if (!perSection.TryGetValue(section, out var mapOffsets))
					{
						mapOffsets = new Dictionary<int, int2>();
						perSection[section] = mapOffsets;
					}

					mapOffsets[idx] = new int2(px, py);
				}
			}

			// Match classic RA2: stop at first unset index 0..7.
			foreach (var kv in perSection)
			{
				var list = new List<int2>(8);
				for (var i = 0; i < 8; i++)
				{
					if (!kv.Value.TryGetValue(i, out var pt))
						break;
					list.Add(pt);
				}

				if (list.Count > 0)
					result[kv.Key] = list.ToArray();
			}

			return result;
		}

		static Dictionary<string, BuildingRulesSmokeData> LoadRulesSmokeData(Map map)
		{
			var result = new Dictionary<string, BuildingRulesSmokeData>(StringComparer.OrdinalIgnoreCase);
			if (!map.TryOpen("rules.ini", out var stream))
				return result;

			string section = null;
			BuildingRulesSmokeData current = null;

			using (var reader = new StreamReader(stream))
			{
				string rawLine;
				while ((rawLine = reader.ReadLine()) != null)
				{
					var semi = rawLine.IndexOf(';');
					var line = (semi >= 0 ? rawLine.Substring(0, semi) : rawLine).Trim();
					if (line.Length == 0)
						continue;

					if (line[0] == '[')
					{
						var close = line.IndexOf(']');
						section = close > 1 ? line.Substring(1, close - 1).Trim() : null;
						current = null;
						continue;
					}

					if (section == null)
						continue;

					var eq = line.IndexOf('=');
					if (eq <= 0)
						continue;

					var key = line.Substring(0, eq).Trim();
					var val = line.Substring(eq + 1).Trim();

					if (key.Equals("CanBeOccupied", StringComparison.OrdinalIgnoreCase))
					{
						if (val.Equals("yes", StringComparison.OrdinalIgnoreCase) || val.Equals("true", StringComparison.OrdinalIgnoreCase) || val == "1")
						{
							current ??= GetOrCreate(result, section);
							current.CanBeOccupied = true;
						}
					}
					else if (key.Equals("DamageParticleSystems", StringComparison.OrdinalIgnoreCase))
					{
						var hasBig = val.Contains("BigGreySmokeSys", StringComparison.OrdinalIgnoreCase);
						var hasSmall = val.Contains("SmallGreySSys", StringComparison.OrdinalIgnoreCase)
							|| val.Contains("SmallGreySmokeSys", StringComparison.OrdinalIgnoreCase);
						if (hasBig || hasSmall)
						{
							current ??= GetOrCreate(result, section);
							current.HasBigSmoke |= hasBig;
							current.HasSmallSmoke |= hasSmall;
						}
					}
					else if (key.Equals("DamageSmokeOffset", StringComparison.OrdinalIgnoreCase))
					{
						var parts = val.Split(',');
						if (parts.Length >= 3 &&
							int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ox) &&
							int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var oy) &&
							int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var oz))
						{
							current ??= GetOrCreate(result, section);
							current.HasSmokeOffset = true;
							current.OffsetX = ox;
							current.OffsetY = oy;
							current.OffsetZ = oz;
						}
					}
				}
			}

			return result;
		}

		static BuildingRulesSmokeData GetOrCreate(Dictionary<string, BuildingRulesSmokeData> dict, string key)
		{
			if (!dict.TryGetValue(key, out var data))
			{
				data = new BuildingRulesSmokeData();
				dict[key] = data;
			}

			return data;
		}

		// Faithful RA2 rising translucent grey smoke particle (rules.ini [BigGreySmoke]/[SmallGreySmoke]: Translucency=50, Velocity=9.0, rising upward).
		sealed class RisingDamageSmokeEffect : IEffect, ISpatiallyPartitionable
		{
			readonly OpenRA.World world;
			readonly Animation anim;
			readonly string palette;
			readonly int zOffset;
			WPos pos;
			int driftZ;
			int age;
			bool registered;
			bool finished;

			public RisingDamageSmokeEffect(OpenRA.World world, WPos startPos, string image, string palette, int zOffset)
			{
				this.world = world;
				pos = startPos;
				this.palette = palette;
				this.zOffset = zOffset;
				driftZ = 42;
				anim = new Animation(world, image);
				anim.PlayThen("idle", () => finished = true);
			}

			public void Tick(OpenRA.World w)
			{
				if (!registered)
				{
					w.ScreenMap.Add(this, pos, anim.Image);
					registered = true;
				}

				if (finished)
				{
					w.AddFrameEndTask(ww =>
					{
						ww.Remove(this);
						ww.ScreenMap.Remove(this);
					});
					return;
				}

				// Advance smoke sprite at ~1/3 speed (StateAIAdvance=4 at 15fps) while drifting gently upward.
				age++;
				if ((age & 1) == 0)
					anim.Tick();

				pos = new WPos(pos.X, pos.Y, pos.Z + driftZ);
				if (driftZ > 16 && (age % 4) == 0)
					driftZ -= 2;

				w.ScreenMap.Update(this, pos, anim.Image);
			}

			public IEnumerable<IRenderable> Render(WorldRenderer wr)
			{
				if (!registered || finished || world.FogObscures(pos))
					yield break;

				var sprite = anim.Image;
				if (sprite == null)
					yield break;

				yield return new SpriteRenderable(
					sprite, pos, WVec.Zero, zOffset, wr.Palette(palette), 1f, 0.5f, float3.Ones, TintModifiers.None, false);
			}
		}
	}
}
