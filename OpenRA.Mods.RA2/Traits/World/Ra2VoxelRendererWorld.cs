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
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenRA.FileSystem;
using OpenRA.Graphics;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Mods.RA2.Traits.Render;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[TraitLocation(SystemActors.World | SystemActors.EditorWorld)]
	[Desc("Caches and renders original Red Alert 2 VXL/HVA models using RA2's native voxel rasterizer and voxels.vpl shade table.")]
	public sealed class Ra2VoxelRendererWorldInfo : TraitInfo
	{
		[Desc("Filename of the RA2 voxel lookup table.")]
		public readonly string VplFilename = "voxels.vpl";

		[Desc("Prefer loading VXL/HVA files from mounted .mix archives over loose mod overrides (avoids pre-darkened OpenRA VXL edits).")]
		public readonly bool PreferOriginalMix = true;

		[Desc("Atlas sheet size for cached indexed voxel sprites (1024 cuts sheet overflows 4x while keeping GPU uploads compact).")]
		public readonly int SheetSize = 1024;

		[Desc("Atlas sheet size for cached 2x HD voxel sprites (2048 cuts 2x sheet count 4x to preserve GPU sprite batching).")]
		public readonly int HdSheetSize = 2048;

		public override object Create(ActorInitializer init) => new Ra2VoxelRendererWorld(init.World, this);
	}

	public sealed class Ra2VoxelRendererWorld : IWorldLoaded, IPrepareWorldRenderables, INotifyActorDisposing
	{
		const int ParallelThreshold2x = 4;
		const int ParallelThreshold1x = 16;
		static readonly ParallelOptions VoxelParallelOptions = new()
		{
			MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1)
		};

		readonly struct PendingRasterJob
		{
			public readonly CacheKey Key;
			public readonly LoadedModel Model;
			public readonly Ra2HvaFile Hva;
			public readonly Ra2Matrix3D WorldMat;
			public readonly int HdScale;

			public PendingRasterJob(CacheKey key, LoadedModel model, Ra2HvaFile hva, in Ra2Matrix3D worldMat, int hdScale)
			{
				Key = key;
				Model = model;
				Hva = hva;
				WorldMat = worldMat;
				HdScale = hdScale;
			}
		}

		sealed class LoadedModel
		{
			public readonly Ra2VxlFile Vxl;
			public readonly Ra2HvaFile Hva;

			public LoadedModel(Ra2VxlFile vxl, Ra2HvaFile hva)
			{
				Vxl = vxl;
				Hva = hva;
			}
		}

		internal readonly struct CacheKey : IEquatable<CacheKey>
		{
			public readonly string Model;
			public readonly int Frame;
			public readonly short FacingIndex;
			public readonly short Facings;
			public readonly byte RampIndex;
			public readonly sbyte PitchKey;
			public readonly sbyte RollKey;
			public readonly bool IsShadow;
			public readonly bool IgnoreHva;

			public CacheKey(string model, int frame, short facingIndex, short facings, byte rampIndex, sbyte pitchKey, sbyte rollKey, bool isShadow, bool ignoreHva)
			{
				Model = model;
				Frame = frame;
				FacingIndex = facingIndex;
				Facings = facings;
				RampIndex = rampIndex;
				PitchKey = pitchKey;
				RollKey = rollKey;
				IsShadow = isShadow;
				IgnoreHva = ignoreHva;
			}

			public bool Equals(CacheKey other)
			{
				return Frame == other.Frame
					&& FacingIndex == other.FacingIndex
					&& Facings == other.Facings
					&& RampIndex == other.RampIndex
					&& PitchKey == other.PitchKey
					&& RollKey == other.RollKey
					&& IsShadow == other.IsShadow
					&& IgnoreHva == other.IgnoreHva
					&& string.Equals(Model, other.Model, StringComparison.Ordinal);
			}

			public override bool Equals(object obj) => obj is CacheKey other && Equals(other);

			public override int GetHashCode()
			{
				var hash = Model != null ? StringComparer.Ordinal.GetHashCode(Model) : 0;
				hash = (hash * 397) ^ Frame;
				hash = (hash * 397) ^ FacingIndex;
				hash = (hash * 397) ^ Facings;
				hash = (hash * 397) ^ RampIndex;
				hash = (hash * 397) ^ PitchKey;
				hash = (hash * 397) ^ RollKey;
				hash = (hash * 397) ^ (IsShadow ? 1 : 0);
				hash = (hash * 397) ^ (IgnoreHva ? 2 : 0);
				return hash;
			}
		}

		readonly OpenRA.World world;
		readonly Ra2VoxelRendererWorldInfo info;
		readonly Ra2VoxelRasterizer rasterizer = new();
		readonly ThreadLocal<Ra2VoxelRasterizer> workerRasterizers = new(() => new Ra2VoxelRasterizer());
		readonly Dictionary<string, LoadedModel> models = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<CacheKey, Sprite> spriteCache = new();
		readonly Dictionary<CacheKey, Sprite> spriteCache2x = new();
		readonly HashSet<CacheKey> pendingKeys = new();
		readonly List<PendingRasterJob> pendingJobs = new();
		Ra2VoxelRasterResult[] pendingResults = Array.Empty<Ra2VoxelRasterResult>();
		Ra2VplFile vpl;
		SheetBuilder sheetBuilder;
		SheetBuilder sheetBuilder2x;
		IReadOnlyPackage[] mixPackages;
		bool disposed;

		public Ra2VoxelRendererWorld(OpenRA.World world, Ra2VoxelRendererWorldInfo info)
		{
			this.world = world;
			this.info = info;
		}

		void IWorldLoaded.WorldLoaded(OpenRA.World w, WorldRenderer wr)
		{
			EnsureInitialized();
		}

		void EnsureInitialized()
		{
			if (disposed || vpl != null)
				return;

			if (info.PreferOriginalMix && Game.ModData?.DefaultFileSystem is OpenRA.FileSystem.FileSystem fs)
			{
				mixPackages = fs.MountedPackages
					.Where(p => p.Name.EndsWith(".mix", StringComparison.OrdinalIgnoreCase))
					.Reverse()
					.ToArray();
			}

			using (var stream = OpenVoxelFile(info.VplFilename))
				vpl = new Ra2VplFile(stream);

			sheetBuilder = new SheetBuilder(SheetType.Indexed, info.SheetSize);
		}

		Stream OpenVoxelFile(string filename)
		{
			if (!TryOpenVoxelFile(filename, out var stream))
				throw new FileNotFoundException($"RA2 voxel asset not found: {filename}", filename);

			return stream;
		}

		bool TryOpenVoxelFile(string filename, out Stream stream)
		{
			if (mixPackages != null)
			{
				foreach (var pkg in mixPackages)
				{
					if (pkg.Contains(filename))
					{
						stream = pkg.GetStream(filename);
						if (stream != null)
							return true;
					}
				}
			}

			return world.Map.TryOpen(filename, out stream);
		}

		LoadedModel GetOrLoadModel(string modelName)
		{
			var key = modelName.ToLowerInvariant();
			if (models.TryGetValue(key, out var loaded))
				return loaded;

			var allowMissingOrMalformed = !string.IsNullOrEmpty(Game.ModData?.Manifest?.ExternalModId);
			try
			{
				Ra2VxlFile vxl;
				using (var vxlStream = OpenVoxelFile(key + ".vxl"))
					vxl = new Ra2VxlFile(vxlStream);

				Ra2HvaFile hva = null;
				if (TryOpenVoxelFile(key + ".hva", out var hvaStream))
				{
					using (hvaStream)
						hva = new Ra2HvaFile(hvaStream);

					if (vxl.Limbs.Length > 0)
						hva.ScaleTranslations(vxl.Limbs[0].Scale);
				}

				loaded = new LoadedModel(vxl, hva);
			}
			catch (Exception ex) when (allowMissingOrMalformed)
			{
				Log.Write("debug", $"Ra2VoxelRendererWorld: failed to load external mod voxel `{key}`: {ex.Message}");
				loaded = null;
			}

			models[key] = loaded;
			return loaded;
		}

		public int GetFrameCount(string modelName)
		{
			if (disposed || string.IsNullOrEmpty(modelName))
				return 1;

			EnsureInitialized();
			var loaded = GetOrLoadModel(modelName);
			return loaded?.Hva != null && loaded.Hva.FrameCount > 0 ? loaded.Hva.FrameCount : 1;
		}

		void IPrepareWorldRenderables.PrepareWorldRenderables(WorldRenderer wr, IReadOnlyList<Actor> onScreenActors)
		{
			if (disposed || onScreenActors.Count == 0)
				return;

			EnsureInitialized();

			var use2x = Game.Renderer != null && Game.Renderer.WorldUpscaleFactor >= 2;
			var activeCache = use2x ? spriteCache2x : spriteCache;
			var hdScale = use2x ? 2 : 1;
			var renderPlayer = world.RenderPlayer;

			pendingJobs.Clear();
			pendingKeys.Clear();

			for (var i = 0; i < onScreenActors.Count; i++)
			{
				var actor = onScreenActors[i];
				if (actor.IsDead || !actor.IsInWorld)
					continue;

				if (renderPlayer != null && !actor.CanBeViewedByPlayer(renderPlayer))
					continue;

				var renders = actor.RenderTraits;
				for (var r = 0; r < renders.Length; r++)
				{
					if (renders[r] is WithRa2VoxelUnit voxelUnit)
						voxelUnit.QueueMissingSprites(actor, this, activeCache, hdScale);
				}
			}

			var jobCount = pendingJobs.Count;
			var threshold = use2x ? ParallelThreshold2x : ParallelThreshold1x;
			if (jobCount < threshold)
			{
				pendingJobs.Clear();
				pendingKeys.Clear();
				return;
			}

			if (pendingResults.Length < jobCount)
				pendingResults = new Ra2VoxelRasterResult[jobCount];

			var jobs = pendingJobs;
			var results = pendingResults;
			var vplTable = vpl;

			Parallel.For(
				0,
				jobCount,
				VoxelParallelOptions,
				() => workerRasterizers.Value,
				(i, _, localRasterizer) =>
				{
					var job = jobs[i];
					results[i] = job.Key.IsShadow
						? localRasterizer.RasterizeShadowPooled(job.Model.Vxl, job.Hva, job.Key.Frame, job.WorldMat, job.HdScale)
						: localRasterizer.RasterizeBodyPooled(job.Model.Vxl, job.Hva, job.Key.Frame, job.WorldMat, vplTable, job.HdScale);
					return localRasterizer;
				},
				_ => { });

			var activeBuilder = use2x ? (sheetBuilder2x ??= new SheetBuilder(SheetType.Indexed, info.HdSheetSize)) : sheetBuilder;
			var spriteScale = use2x ? 0.5f : 1f;

			for (var i = 0; i < jobCount; i++)
			{
				var job = pendingJobs[i];
				var result = pendingResults[i];
				try
				{
					var sprite = activeBuilder.AddRowCommitted(result.Pixels, SpriteFrameType.Indexed8, result.Size, 0f, result.SpriteOffset, spriteScale);
					activeCache[job.Key] = sprite;
				}
				finally
				{
					Ra2VoxelRasterizer.ReturnPooledBuffer(result.Pixels);
					pendingResults[i] = default;
				}
			}

			pendingJobs.Clear();
			pendingKeys.Clear();
		}

		internal void QueueSpriteIfMissing(
			Dictionary<CacheKey, Sprite> activeCache,
			int hdScale,
			string modelName,
			int frame,
			WAngle openRaFacing,
			int facings,
			byte rampIndex,
			bool isShadow,
			WAngle pitch = default,
			WAngle roll = default,
			float3 pitchPivot = default,
			bool ignoreHva = false)
		{
			if (string.IsNullOrEmpty(modelName))
				return;

			var modelKey = modelName.ToLowerInvariant();
			var loaded = GetOrLoadModel(modelKey);
			if (loaded == null)
				return;

			var clampedFacings = Math.Clamp(facings, 1, 256);
			var facingIndex = (short)Ra2VoxelMath.QuantizeFacingIndex(openRaFacing, clampedFacings);
			var normalizedRamp = rampIndex < Ra2VoxelMath.RampMatrices.Length ? rampIndex : (byte)0;
			var pitchKey = QuantizeTilt(pitch);
			var rollKey = QuantizeTilt(roll);

			var hva = ignoreHva ? null : loaded.Hva;
			var normalizedFrame = hva != null && hva.FrameCount > 0
				? ((frame % hva.FrameCount) + hva.FrameCount) % hva.FrameCount
				: 0;

			var key = new CacheKey(modelKey, normalizedFrame, facingIndex, (short)clampedFacings, normalizedRamp, pitchKey, rollKey, isShadow, ignoreHva);
			if (activeCache.ContainsKey(key) || !pendingKeys.Add(key))
				return;

			var worldMat = BuildWorldMatrix(facingIndex, clampedFacings, normalizedRamp, pitchKey, rollKey, pitchPivot);
			pendingJobs.Add(new PendingRasterJob(key, loaded, hva, worldMat, hdScale));
		}

		public Sprite GetSprite(
			string modelName,
			int frame,
			WAngle openRaFacing,
			int facings,
			byte rampIndex,
			bool isShadow,
			WAngle pitch = default,
			WAngle roll = default,
			float3 pitchPivot = default,
			bool ignoreHva = false,
			bool allowHd = true)
		{
			if (disposed || string.IsNullOrEmpty(modelName))
				return null;

			EnsureInitialized();

			var clampedFacings = Math.Clamp(facings, 1, 256);
			var facingIndex = (short)Ra2VoxelMath.QuantizeFacingIndex(openRaFacing, clampedFacings);
			var normalizedRamp = rampIndex < Ra2VoxelMath.RampMatrices.Length ? rampIndex : (byte)0;

			// Quantize optional aircraft pitch/roll to 1/32 turn steps (11.25 deg) so cache stays compact
			var pitchKey = QuantizeTilt(pitch);
			var rollKey = QuantizeTilt(roll);

			var modelKey = modelName.ToLowerInvariant();
			var loaded = GetOrLoadModel(modelKey);
			if (loaded == null)
				return null;

			var hva = ignoreHva ? null : loaded.Hva;
			var normalizedFrame = hva != null && hva.FrameCount > 0
				? ((frame % hva.FrameCount) + hva.FrameCount) % hva.FrameCount
				: 0;

			var use2x = allowHd && Game.Renderer != null && Game.Renderer.WorldUpscaleFactor >= 2;
			var activeCache = use2x ? spriteCache2x : spriteCache;

			var key = new CacheKey(modelKey, normalizedFrame, facingIndex, (short)clampedFacings, normalizedRamp, pitchKey, rollKey, isShadow, ignoreHva);
			if (activeCache.TryGetValue(key, out var cached))
				return cached;

			var worldMat = BuildWorldMatrix(facingIndex, clampedFacings, normalizedRamp, pitchKey, rollKey, pitchPivot);

			var hdScale = use2x ? 2 : 1;
			var result = isShadow
				? rasterizer.RasterizeShadow(loaded.Vxl, hva, normalizedFrame, worldMat, hdScale, reuseOutputBuffer: true)
				: rasterizer.RasterizeBody(loaded.Vxl, hva, normalizedFrame, worldMat, vpl, hdScale, reuseOutputBuffer: true);

			var activeBuilder = use2x ? (sheetBuilder2x ??= new SheetBuilder(SheetType.Indexed, info.HdSheetSize)) : sheetBuilder;
			var sprite = activeBuilder.AddRowCommitted(result.Pixels, SpriteFrameType.Indexed8, result.Size, 0f, result.SpriteOffset, use2x ? 0.5f : 1f);
			activeCache[key] = sprite;
			return sprite;
		}

		public Rectangle GetProjectedBounds(
			string modelName,
			int frame,
			WAngle openRaFacing,
			int facings,
			byte rampIndex,
			bool isShadow,
			in float3 screenPos,
			in float2 visualOffset,
			int padding = 1,
			WAngle pitch = default,
			WAngle roll = default,
			float3 pitchPivot = default,
			bool ignoreHva = false)
		{
			if (disposed || string.IsNullOrEmpty(modelName))
				return Rectangle.Empty;

			EnsureInitialized();

			var loaded = GetOrLoadModel(modelName.ToLowerInvariant());
			if (loaded == null)
				return Rectangle.Empty;

			var clampedFacings = Math.Clamp(facings, 1, 256);
			var facingIndex = (short)Ra2VoxelMath.QuantizeFacingIndex(openRaFacing, clampedFacings);
			var normalizedRamp = rampIndex < Ra2VoxelMath.RampMatrices.Length ? rampIndex : (byte)0;
			var pitchKey = QuantizeTilt(pitch);
			var rollKey = QuantizeTilt(roll);

			var hva = ignoreHva ? null : loaded.Hva;
			var normalizedFrame = hva != null && hva.FrameCount > 0
				? ((frame % hva.FrameCount) + hva.FrameCount) % hva.FrameCount
				: 0;

			var worldMat = BuildWorldMatrix(facingIndex, clampedFacings, normalizedRamp, pitchKey, rollKey, pitchPivot);
			if (!Ra2VoxelRasterizer.TryComputeProjectedBounds(loaded.Vxl, hva, normalizedFrame, worldMat, isShadow, out var minX, out var minY, out var maxX, out var maxY))
				return Rectangle.Empty;

			var ox = screenPos.X + visualOffset.X;
			var oy = screenPos.Y + visualOffset.Y;
			var left = (int)MathF.Floor(ox + minX) - padding;
			var top = (int)MathF.Floor(oy + minY) - padding;
			var right = (int)MathF.Ceiling(ox + maxX) + padding;
			var bottom = (int)MathF.Ceiling(oy + maxY) + padding;
			return Rectangle.FromLTRB(left, top, right, bottom);
		}

		static Ra2Matrix3D BuildWorldMatrix(short facingIndex, int clampedFacings, byte normalizedRamp, sbyte pitchKey, sbyte rollKey, in float3 pitchPivot)
		{
			var yaw = Ra2VoxelMath.FacingIndexToRa2YawRadians(facingIndex, clampedFacings);
			var rotMat = Ra2Matrix3D.CreateRotationZ(yaw);
			if (pitchKey != 0)
			{
				var pitchRot = Ra2Matrix3D.CreateRotationY(-pitchKey * (MathF.PI / 16f));
				if (pitchPivot.X != 0f || pitchPivot.Y != 0f || pitchPivot.Z != 0f)
				{
					pitchRot = Ra2Matrix3D.Multiply(
						Ra2Matrix3D.CreateTranslation(pitchPivot.X, pitchPivot.Y, pitchPivot.Z),
						Ra2Matrix3D.Multiply(pitchRot, Ra2Matrix3D.CreateTranslation(-pitchPivot.X, -pitchPivot.Y, -pitchPivot.Z)));
				}

				rotMat = Ra2Matrix3D.Multiply(rotMat, pitchRot);
			}

			if (rollKey != 0)
				rotMat = Ra2Matrix3D.Multiply(rotMat, Ra2Matrix3D.CreateRotationX(rollKey * (MathF.PI / 16f)));

			var rampMat = Ra2VoxelMath.GetRampMatrix(normalizedRamp);
			var modelMat = Ra2Matrix3D.Multiply(rampMat, rotMat);
			return Ra2Matrix3D.Multiply(Ra2VoxelMath.IsoView, modelMat);
		}

		static sbyte QuantizeTilt(WAngle angle)
		{
			var a = angle.Angle & 1023;
			if (a > 512)
				a -= 1024;
			return (sbyte)Math.Clamp((int)MathF.Round(a / 32f), -16, 16);
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			if (disposed)
				return;

			disposed = true;
			pendingJobs.Clear();
			pendingKeys.Clear();
			pendingResults = Array.Empty<Ra2VoxelRasterResult>();
			spriteCache.Clear();
			spriteCache2x.Clear();
			models.Clear();
			workerRasterizers.Dispose();
			sheetBuilder?.Dispose();
			sheetBuilder = null;
			sheetBuilder2x?.Dispose();
			sheetBuilder2x = null;
		}
	}
}
