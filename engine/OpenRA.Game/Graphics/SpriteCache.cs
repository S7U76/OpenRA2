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
using System.Threading.Tasks;
using OpenRA.FileSystem;
using OpenRA.Primitives;

namespace OpenRA.Graphics
{
	public sealed class SpriteCache : IDisposable
	{
		public readonly Dictionary<SheetType, SheetBuilder> SheetBuilders;
		readonly ISpriteLoader[] loaders;
		readonly IReadOnlyFileSystem fileSystem;

		readonly Dictionary<int, (int[] Frames, MiniYamlNode.SourceLocation Location, int ShadowNormalizeFrom, byte ShadowPaletteIndex)> spriteReservations = new();
		readonly Dictionary<int, (int[] Frames, MiniYamlNode.SourceLocation Location)> frameReservations = new();
		readonly Dictionary<string, List<int>> reservationsByFilename = new();

		readonly Dictionary<int, ISpriteFrame[]> resolvedFrames = new();
		readonly Dictionary<int, Sprite[]> resolvedSprites = new();

		readonly Dictionary<int, (string Filename, MiniYamlNode.SourceLocation Location)> missingFiles = new();
		Sprite fallbackEmptySprite;

		sealed class EmptyStubSpriteFrame : ISpriteFrame
		{
			public SpriteFrameType Type => SpriteFrameType.Indexed8;
			public Size Size => new(1, 1);
			public Size FrameSize => new(1, 1);
			public float2 Offset => float2.Zero;
			public byte[] Data { get; } = new byte[1];
			public bool DisableExportPadding => true;
		}

		Sprite GetOrCreateEmptyFallbackSprite()
		{
			return fallbackEmptySprite ??= AddFrame(new EmptyStubSpriteFrame());
		}

		int nextReservationToken = 1;

		public SpriteCache(IReadOnlyFileSystem fileSystem, ISpriteLoader[] loaders, int bgraSheetSize, int indexedSheetSize, int bgraSheetMargin = 1, int indexedSheetMargin = 1)
		{
			SheetBuilders = new Dictionary<SheetType, SheetBuilder>
			{
				{ SheetType.Indexed, new SheetBuilder(SheetType.Indexed, indexedSheetSize, indexedSheetMargin) },
				{ SheetType.BGRA, new SheetBuilder(SheetType.BGRA, bgraSheetSize, bgraSheetMargin) }
			};

			this.fileSystem = fileSystem;
			this.loaders = loaders;
		}

		sealed class NormalizedShadowSpriteFrame : ISpriteFrame
		{
			public SpriteFrameType Type => SpriteFrameType.Indexed8;
			public Size Size { get; }
			public Size FrameSize { get; }
			public float2 Offset { get; }
			public byte[] Data { get; }
			public bool DisableExportPadding { get; }

			public NormalizedShadowSpriteFrame(ISpriteFrame source, byte shadowIndex)
			{
				Size = source.Size;
				FrameSize = source.FrameSize;
				Offset = source.Offset;
				DisableExportPadding = source.DisableExportPadding;
				var src = source.Data;
				var dst = new byte[src.Length];
				for (var i = 0; i < src.Length; i++)
					if (src[i] != 0)
						dst[i] = shadowIndex;
				Data = dst;
			}
		}

		static bool NeedsShadowNormalization(ISpriteFrame frame, byte shadowIndex)
		{
			if (frame == null || frame.Type != SpriteFrameType.Indexed8 || frame.Data == null)
				return false;

			var data = frame.Data;
			for (var i = 0; i < data.Length; i++)
			{
				var b = data[i];
				if (b != 0 && b != shadowIndex)
					return true;
			}

			return false;
		}

		public int ReserveSprites(string filename, IEnumerable<int> frames, MiniYamlNode.SourceLocation location, int shadowNormalizeFrom = -1, byte shadowPaletteIndex = 1)
		{
			var token = nextReservationToken++;
			spriteReservations[token] = (frames?.ToArray(), location, shadowNormalizeFrom, shadowPaletteIndex);
			reservationsByFilename.GetOrAdd(filename, _ => new List<int>()).Add(token);
			return token;
		}

		public int ReserveFrames(string filename, IEnumerable<int> frames, MiniYamlNode.SourceLocation location)
		{
			var token = nextReservationToken++;
			frameReservations[token] = (frames?.ToArray(), location);
			reservationsByFilename.GetOrAdd(filename, _ => new List<int>()).Add(token);
			return token;
		}

		static ISpriteFrame[] GetFrames(IReadOnlyFileSystem fileSystem, string filename, ISpriteLoader[] loaders, out TypeDictionary metadata)
		{
			metadata = null;
			if (!fileSystem.TryOpen(filename, out var stream))
				return null;

			using (stream)
			{
				foreach (var loader in loaders)
					if (loader.TryParseSprite(stream, filename, out var frames, out metadata))
						return frames;

				return null;
			}
		}

		public void LoadReservations(ModData modData, Action<float> reportProgress = null)
		{
			foreach (var sb in SheetBuilders.Values)
				sb.Current.CreateBuffer();

			var spriteCache = new Dictionary<int, Sprite>();
			var loaded = 0;
			var lastUiUpdateTick = Environment.TickCount64;
			var hasExternalMod = !string.IsNullOrEmpty(modData?.Manifest?.ExternalModId)
				|| !string.IsNullOrEmpty(Game.Settings?.Game?.ExternalMod);
			var entries = reservationsByFilename.ToArray();
			const int DecodeChunkSize = 64;
			var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(4, Environment.ProcessorCount) };
			var ioLock = new object();
			var decodedChunk = new ISpriteFrame[DecodeChunkSize][];

			for (var chunkStart = 0; chunkStart < entries.Length; chunkStart += DecodeChunkSize)
			{
				var chunkCount = Math.Min(DecodeChunkSize, entries.Length - chunkStart);
				Parallel.For(0, chunkCount, parallelOptions, offset =>
				{
					var filename = entries[chunkStart + offset].Key;
					byte[] rawBytes;
					lock (ioLock)
					{
						if (!fileSystem.TryOpen(filename, out var stream))
						{
							decodedChunk[offset] = null;
							return;
						}

						using (stream)
							rawBytes = stream.ReadAllBytes();
					}

					ISpriteFrame[] frames = null;
					using (var ms = new MemoryStream(rawBytes, writable: false))
					{
						foreach (var loader in loaders)
						{
							ms.Position = 0;
							if (loader.TryParseSprite(ms, filename, out frames, out _))
								break;
						}
					}

					decodedChunk[offset] = frames;
				});

				for (var offset = 0; offset < chunkCount; offset++)
				{
					var (filename, tokens) = entries[chunkStart + offset];
					var nowTick = Environment.TickCount64;
					if (reportProgress == null && nowTick - lastUiUpdateTick >= 120)
					{
						lastUiUpdateTick = nowTick;
						modData.LoadScreen?.Display();
					}

					var loadedFrames = decodedChunk[offset];
					decodedChunk[offset] = null;
					foreach (var token in tokens)
					{
						if (frameReservations.TryGetValue(token, out var r))
						{
							if (loadedFrames != null)
							{
								if (r.Frames != null)
								{
									var resolved = new ISpriteFrame[loadedFrames.Length];
									foreach (var i in r.Frames)
									{
										if (i >= 0 && i < loadedFrames.Length)
											resolved[i] = loadedFrames[i];
										else if (hasExternalMod && loadedFrames.Length > 0)
										{
											var clamped = Math.Clamp(i, 0, loadedFrames.Length - 1);
											resolved[clamped] = loadedFrames[clamped];
										}
										else
											resolved[i] = loadedFrames[i];
									}

									resolvedFrames[token] = resolved;
								}
								else
									resolvedFrames[token] = loadedFrames;
							}
							else
							{
								resolvedFrames[token] = null;
								missingFiles[token] = (filename, r.Location);
							}
						}

						if (spriteReservations.TryGetValue(token, out var sr))
						{
							if (loadedFrames != null)
							{
								var resolved = new Sprite[loadedFrames.Length];
								var frames = sr.Frames ?? Enumerable.Range(0, loadedFrames.Length);
								foreach (var i in frames)
								{
									var idx = i;
									if (idx < 0 || idx >= loadedFrames.Length)
									{
										if (hasExternalMod && loadedFrames.Length > 0)
											idx = Math.Clamp(idx, 0, loadedFrames.Length - 1);
										else
											throw new IndexOutOfRangeException($"Frame {idx} out of range for {filename} (0..{loadedFrames.Length - 1})");
									}

									if (sr.ShadowNormalizeFrom >= 0 && idx >= sr.ShadowNormalizeFrom
										&& NeedsShadowNormalization(loadedFrames[idx], sr.ShadowPaletteIndex))
									{
										var normKey = -(idx + 1);
										resolved[idx] = spriteCache.GetOrAdd(normKey,
											_ => AddFrame(new NormalizedShadowSpriteFrame(loadedFrames[idx], sr.ShadowPaletteIndex)));
									}
									else
									{
										resolved[idx] = spriteCache.GetOrAdd(idx,
											f => AddFrame(loadedFrames[f]));
									}
								}

								resolvedSprites[token] = resolved;
							}
							else if (hasExternalMod)
							{
								Log.Write("debug", $"[ExternalMod] Using invisible stub frame for unreadable/missing sprite '{filename}'.");
								resolvedSprites[token] = new[] { GetOrCreateEmptyFallbackSprite() };
							}
							else
							{
								resolvedSprites[token] = null;
								missingFiles[token] = (filename, sr.Location);
							}
						}
					}

					spriteCache.Clear();
					loaded++;
					if (reportProgress != null)
					{
						var nowProg = Environment.TickCount64;
						if (loaded == entries.Length || nowProg - lastUiUpdateTick >= 100)
						{
							lastUiUpdateTick = nowProg;
							reportProgress(loaded / (float)entries.Length);
						}
					}
				}
			}

			spriteReservations.Clear();
			frameReservations.Clear();
			reservationsByFilename.Clear();

			foreach (var sb in SheetBuilders.Values)
				sb.Current.ReleaseBuffer();
		}

		Sprite AddFrame(ISpriteFrame frame)
		{
			var sprite = SheetBuilders[SheetBuilder.FrameTypeToSheetType(frame.Type)].Add(frame);
			var stride = frame.Type == SpriteFrameType.Indexed8 ? 1 :
				frame.Type == SpriteFrameType.Bgra32 || frame.Type == SpriteFrameType.Rgba32 ? 4 : 0;
			if (stride == 0 || frame.Size.Width == 0 || frame.Size.Height == 0)
				return sprite;

			// Index zero is transparent in unit palettes. Truecolor frames use their alpha channel.
			var left = frame.Size.Width;
			var top = frame.Size.Height;
			var right = 0;
			var bottom = 0;
			var data = frame.Data;
			var i = stride - 1;
			for (var y = 0; y < frame.Size.Height; y++)
				for (var x = 0; x < frame.Size.Width; x++, i += stride)
					if (data[i] != 0)
					{
						left = Math.Min(left, x);
						top = Math.Min(top, y);
						right = Math.Max(right, x + 1);
						bottom = y + 1;
					}

			var contentBounds = right > left ? Rectangle.FromLTRB(left, top, right, bottom) : Rectangle.Empty;
			return new Sprite(sprite.Sheet, sprite.Bounds, sprite.ZRamp, sprite.Offset, sprite.Channel, sprite.BlendMode, contentBounds: contentBounds);
		}

		public Sprite[] ResolveSprites(int token)
		{
			var resolved = resolvedSprites[token];
			resolvedSprites.Remove(token);
			if (missingFiles.TryGetValue(token, out var r))
				throw new FileNotFoundException($"{r.Location}: {r.Filename} not found", r.Filename);

			return resolved;
		}

		public ISpriteFrame[] ResolveFrames(int token)
		{
			var resolved = resolvedFrames[token];
			resolvedFrames.Remove(token);
			if (missingFiles.TryGetValue(token, out var r))
				throw new FileNotFoundException($"{r.Location}: {r.Filename} not found", r.Filename);

			return resolved;
		}

		public IEnumerable<(string Filename, MiniYamlNode.SourceLocation Location)> MissingFiles => missingFiles.Values.ToHashSet();

		public void Dispose()
		{
			foreach (var sb in SheetBuilders.Values)
				sb.Dispose();
		}
	}
}
