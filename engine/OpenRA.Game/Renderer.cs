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
using System.Threading;
using OpenRA.FileFormats;
using OpenRA.Graphics;
using OpenRA.Primitives;
using OpenRA.Support;

namespace OpenRA
{
	public sealed class Renderer : IDisposable
	{
		enum RenderType { None, World, UI }

		const int MaxHdWorldBufferDim = 4096;

		public SpriteRenderer WorldSpriteRenderer { get; }
		public RgbaSpriteRenderer WorldRgbaSpriteRenderer { get; }
		public RgbaColorRenderer WorldRgbaColorRenderer { get; }
		public ModelRenderer WorldModelRenderer { get; }
		public RgbaColorRenderer RgbaColorRenderer { get; }
		public SpriteRenderer SpriteRenderer { get; }
		public RgbaSpriteRenderer RgbaSpriteRenderer { get; }

		public bool WindowHasInputFocus => Window.HasInputFocus;
		public bool WindowIsSuspended => Window.IsSuspended;

		public IReadOnlyDictionary<string, SpriteFont> Fonts;

		internal IPlatformWindow Window { get; }
		internal IGraphicsContext Context { get; }

		internal int SheetSize { get; }
		internal int TempBufferSize { get; }

		readonly IVertexBuffer<Vertex> tempBuffer;
		readonly Stack<Rectangle> scissorState = new();

		IFrameBuffer screenBuffer;
		Sprite screenSprite;

		IFrameBuffer worldBuffer;
		Sheet worldSheet;
		Sprite worldSprite;
		IFrameBuffer readbackBuffer;
		Size readbackBufferSize;
		Size lastMaximumViewportSize;
		Size lastWorldViewportSize;
		int lastHdVoxelScale = 1;
		int lastWorldUpscaleFactor = 1;
		bool depthBufferEnabled;

		public Size WorldFrameBufferSize => worldSheet.Size;
		public int WorldDownscaleFactor { get; private set; } = 1;
		public int WorldUpscaleFactor { get; private set; } = 1;

		SheetBuilder fontSheetBuilder;
		readonly IPlatform platform;

		float depthMargin;

		Size lastBufferSize = new(-1, -1);

		Rectangle lastWorldViewport = Rectangle.Empty;
		ITexture currentPaletteTexture;
		IBatchRenderer currentBatchRenderer;
		RenderType renderType = RenderType.None;

		public Renderer(IPlatform platform, GraphicSettings graphicSettings)
		{
			this.platform = platform;
			var resolution = GetResolution(graphicSettings);

			Window = platform.CreateWindow(new Size(resolution.Width, resolution.Height),
				graphicSettings.Mode, graphicSettings.UIScale, graphicSettings.BatchSize,
				graphicSettings.VideoDisplay, graphicSettings.GLProfile, !graphicSettings.DisableLegacyGL);

			Context = Window.Context;

			TempBufferSize = graphicSettings.BatchSize;
			SheetSize = graphicSettings.SheetSize;

			WorldSpriteRenderer = new SpriteRenderer(this, Context.CreateShader("combined"));
			WorldRgbaSpriteRenderer = new RgbaSpriteRenderer(WorldSpriteRenderer);
			WorldRgbaColorRenderer = new RgbaColorRenderer(WorldSpriteRenderer);
			WorldModelRenderer = new ModelRenderer(this, Context.CreateShader("model"));
			SpriteRenderer = new SpriteRenderer(this, Context.CreateShader("combined"));
			RgbaSpriteRenderer = new RgbaSpriteRenderer(SpriteRenderer);
			RgbaColorRenderer = new RgbaColorRenderer(SpriteRenderer);

			tempBuffer = Context.CreateVertexBuffer(TempBufferSize);
		}

		static Size GetResolution(GraphicSettings graphicsSettings)
		{
			var size = (graphicsSettings.Mode == WindowMode.Windowed)
				? graphicsSettings.WindowedSize
				: graphicsSettings.FullscreenSize;
			return new Size(size.X, size.Y);
		}

		public void SetUIScale(float scale)
		{
			Window.SetScaleModifier(scale);
		}

		public void InitializeFonts(ModData modData)
		{
			if (Fonts != null)
				foreach (var font in Fonts.Values)
					font.Dispose();
			using (new PerfTimer("SpriteFonts"))
			{
				fontSheetBuilder?.Dispose();
				fontSheetBuilder = new SheetBuilder(SheetType.BGRA, 512);
				Fonts = modData.Manifest.Get<Fonts>().FontList.ToDictionary(x => x.Key,
					x => new SpriteFont(x.Value.Font, modData.DefaultFileSystem.Open(x.Value.Font).ReadAllBytes(),
										x.Value.Size, x.Value.Ascender, Window.EffectiveWindowScale, fontSheetBuilder));
			}

			Window.OnWindowScaleChanged += (oldNative, oldEffective, newNative, newEffective) =>
			{
				Game.RunAfterTick(() =>
				{
					// Recalculate downscaling factor for the new window scale
					SetMaximumViewportSize(lastMaximumViewportSize);

					ChromeProvider.SetDPIScale(newEffective);

					foreach (var f in Fonts)
						f.Value.SetScale(newEffective);
				});
			};
		}

		public void InitializeDepthBuffer(MapGrid mapGrid)
		{
			// The depth buffer needs to be initialized with enough range to cover:
			//  - the height of the screen
			//  - the z-offset of tiles from MaxTerrainHeight below the bottom of the screen (pushed into view)
			//  - additional z-offset from actors on top of MaxTerrainHeight terrain
			//  - a small margin so that tiles rendered partially above the top edge of the screen aren't pushed behind the clip plane
			// We need an offset of mapGrid.MaximumTerrainHeight * mapGrid.TileSize.Height / 2 to cover the terrain height
			// and choose to use mapGrid.MaximumTerrainHeight * mapGrid.TileSize.Height / 4 for each of the actor and top-edge cases
			depthMargin = mapGrid == null || !mapGrid.EnableDepthBuffer ? 0 : mapGrid.TileSize.Height * mapGrid.MaximumTerrainHeight;
		}

		void BeginFrame()
		{
			Context.Clear();

			var surfaceSize = Window.SurfaceSize;
			var surfaceBufferSize = surfaceSize.NextPowerOf2();

			if (screenSprite == null || screenSprite.Sheet.Size != surfaceBufferSize)
			{
				screenBuffer?.Dispose();

				// Render the screen into a frame buffer to simplify reading back screenshots
				screenBuffer = Context.CreateFrameBuffer(surfaceBufferSize, Color.FromArgb(0xFF, 0, 0, 0));
			}

			if (screenSprite == null || surfaceSize.Width != screenSprite.Bounds.Width || -surfaceSize.Height != screenSprite.Bounds.Height)
			{
				var screenSheet = new Sheet(SheetType.BGRA, screenBuffer.Texture);

				// Flip sprite in Y to match OpenGL's bottom-left origin
				var screenBounds = Rectangle.FromLTRB(0, surfaceSize.Height, surfaceSize.Width, 0);
				screenSprite = new Sprite(screenSheet, screenBounds, TextureChannel.RGBA);
			}

			// In HiDPI windows we follow Apple's convention of defining window coordinates as for standard resolution windows
			// but to have a higher resolution backing surface with more than 1 texture pixel per viewport pixel.
			// We must convert the surface buffer size to a viewport size - in general this is NOT just the window size
			// rounded to the next power of two, as the NextPowerOf2 calculation is done in the surface pixel coordinates
			var scale = Window.EffectiveWindowScale;
			var bufferSize = new Size((int)(surfaceBufferSize.Width / scale), (int)(surfaceBufferSize.Height / scale));
			if (lastBufferSize != bufferSize)
			{
				SpriteRenderer.SetViewportParams(bufferSize, 1, 0f, int2.Zero);
				lastBufferSize = bufferSize;
			}
		}

		static int DesiredHdUpscale => Game.Settings?.Graphics?.HdVoxelScale >= 2 ? 2 : 1;

		public static Size ComputeWorldBufferSize(Size maxViewportSize, Size surfaceSize, float depthMargin, int desiredUpscale)
		{
			var baseSize = depthMargin == 0
				? new Size(Math.Min(maxViewportSize.Width, 2 * surfaceSize.Width), Math.Min(maxViewportSize.Height, 2 * surfaceSize.Height)).NextPowerOf2()
				: maxViewportSize.NextPowerOf2();

			if (desiredUpscale <= 1)
				return baseSize;

			var hdSize = new Size(maxViewportSize.Width * desiredUpscale, maxViewportSize.Height * desiredUpscale).NextPowerOf2();
			return new Size(
				Math.Max(baseSize.Width, Math.Min(hdSize.Width, MaxHdWorldBufferDim)),
				Math.Max(baseSize.Height, Math.Min(hdSize.Height, MaxHdWorldBufferDim)));
		}

		public static void ResolveWorldScale(Size viewportSize, Size bufferSize, int desiredUpscale, out int upscale, out int downscale)
		{
			if (desiredUpscale > 1 && viewportSize.Width * desiredUpscale <= bufferSize.Width && viewportSize.Height * desiredUpscale <= bufferSize.Height)
			{
				upscale = desiredUpscale;
				downscale = 1;
				return;
			}

			upscale = 1;
			downscale = 1;
			while (viewportSize.Width / downscale > bufferSize.Width || viewportSize.Height / downscale > bufferSize.Height)
				downscale++;
		}

		public void SetMaximumViewportSize(Size size)
		{
			// Aim to render the world into a framebuffer at 1:1 scaling (or 2x when HD voxels are enabled, capped at 4096)
			// which is then up/downscaled to provide crisp scaling and avoid depth-buffer artifacts.
			var desiredUpscale = DesiredHdUpscale;
			lastHdVoxelScale = desiredUpscale;
			var worldBufferSize = ComputeWorldBufferSize(size, Window.SurfaceSize, depthMargin, desiredUpscale);

			if (worldSprite == null || worldSheet.Size != worldBufferSize)
			{
				worldBuffer?.Dispose();

				// If enableWorldFrameBufferDownscale and the world is more than twice the size of the final output size do we allow it to be downsampled!
				worldBuffer = Context.CreateFrameBuffer(worldBufferSize);

				// Pixel art scaling mode is a customized bilinear sampling
				worldBuffer.Texture.ScaleFilter = TextureScaleFilter.Linear;
				worldSheet = new Sheet(SheetType.BGRA, worldBuffer.Texture);

				// Invalidate cached state to force a shader update
				lastWorldViewport = Rectangle.Empty;
				lastWorldUpscaleFactor = 0;
				worldSprite = null;
			}

			lastMaximumViewportSize = size;
		}

		// Finalize WorldUpscaleFactor and buffer allocation BEFORE PrepareRenderables so voxel sprites
		// always match the exact world framebuffer scale for the current frame (zero 1-frame zoom mismatch).
		public void PrepareWorldViewport(Rectangle worldViewport)
		{
			if (worldSheet == null)
				return;

			var desiredUpscale = DesiredHdUpscale;
			if (desiredUpscale != lastHdVoxelScale && lastMaximumViewportSize.Width > 0 && lastMaximumViewportSize.Height > 0)
				SetMaximumViewportSize(lastMaximumViewportSize);

			ResolveWorldScale(worldViewport.Size, worldSheet.Size, desiredUpscale, out var upscale, out var downscale);
			WorldUpscaleFactor = upscale;
			WorldDownscaleFactor = downscale;
		}

		public void BeginWorld(Rectangle worldViewport)
		{
			if (renderType != RenderType.None)
				throw new InvalidOperationException($"BeginWorld called with renderType = {renderType}, expected RenderType.None.");

			BeginFrame();

			if (worldSheet == null)
				throw new InvalidOperationException("BeginWorld called before SetMaximumViewportSize has been set.");

			PrepareWorldViewport(worldViewport);

			if (worldSprite == null || worldViewport.Size != lastWorldViewportSize || WorldUpscaleFactor != lastWorldUpscaleFactor)
			{
				var vw = worldViewport.Size.Width;
				var vh = worldViewport.Size.Height;
				var s = new Size(vw * WorldUpscaleFactor / WorldDownscaleFactor, vh * WorldUpscaleFactor / WorldDownscaleFactor);
				worldSprite = new Sprite(worldSheet, new Rectangle(int2.Zero, s), TextureChannel.RGBA);
				lastWorldViewportSize = worldViewport.Size;
			}

			worldBuffer.Bind();

			if (lastWorldViewport != worldViewport || lastWorldUpscaleFactor != WorldUpscaleFactor)
			{
				WorldSpriteRenderer.SetViewportParams(worldSheet.Size, WorldDownscaleFactor, depthMargin, worldViewport.Location, WorldUpscaleFactor);
				WorldModelRenderer.SetViewportParams();

				lastWorldViewport = worldViewport;
				lastWorldUpscaleFactor = WorldUpscaleFactor;
			}

			renderType = RenderType.World;
		}

		public void BeginUI()
		{
			if (renderType == RenderType.World)
			{
				// Complete world rendering
				Flush();
				worldBuffer.Unbind();

				// Render the world buffer into the UI buffer
				screenBuffer.Bind();

				var scale = Window.EffectiveWindowScale;
				var bufferScale = new float3((int)(screenSprite.Bounds.Width / scale) / worldSprite.Size.X, (int)(-screenSprite.Bounds.Height / scale) / worldSprite.Size.Y, 1f);

				// Use crisp pixel-art antialiasing when magnifying worldBuffer; use pure hardware bilinear SSAA when minifying a 2x worldBuffer.
				var pxPerTx = Window.SurfaceSize.Height > worldSprite.Bounds.Height
					? Window.SurfaceSize.Height * 1f / worldSprite.Bounds.Height
					: 0f;
				SpriteRenderer.SetAntialiasingPixelsPerTexel(pxPerTx);
				RgbaSpriteRenderer.DrawSprite(worldSprite, float3.Zero, bufferScale);
				Flush();
				SpriteRenderer.SetAntialiasingPixelsPerTexel(0);
			}
			else
			{
				// World rendering was skipped
				BeginFrame();
				screenBuffer.Bind();
			}

			renderType = RenderType.UI;
		}

		public void SetPalette(HardwarePalette palette)
		{
			// Note: palette.Texture and palette.ColorShifts are updated at the same time
			// so we only need to check one of the two to know whether we must update the textures
			if (palette.Texture == currentPaletteTexture)
				return;

			Flush();
			currentPaletteTexture = palette.Texture;

			SpriteRenderer.SetPalette(currentPaletteTexture, palette.ColorShifts);
			WorldSpriteRenderer.SetPalette(currentPaletteTexture, palette.ColorShifts);
			WorldModelRenderer.SetPalette(currentPaletteTexture);
		}

		public void EndFrame(IInputHandler inputHandler)
		{
			if (renderType != RenderType.UI)
				throw new InvalidOperationException($"EndFrame called with renderType = {renderType}, expected RenderType.UI.");

			Flush();

			screenBuffer.Unbind();

			// Render the compositor buffers to the screen
			// HACK / PERF: Fudge the coordinates to cover the actual window while keeping the buffer viewport parameters
			// This saves us two redundant (and expensive) SetViewportParams each frame
			RgbaSpriteRenderer.DrawSprite(screenSprite, new float3(0, lastBufferSize.Height, 0), new float3(lastBufferSize.Width / screenSprite.Size.X, -lastBufferSize.Height / screenSprite.Size.Y, 1f));
			Flush();

			Window.PumpInput(inputHandler);
			Context.Present();

			renderType = RenderType.None;
		}

		public void DrawBatch(Vertex[] vertices, int numVertices, PrimitiveType type)
		{
			tempBuffer.SetData(vertices, numVertices);
			DrawBatch(tempBuffer, 0, numVertices, type);
		}

		public void DrawBatch(ref Vertex[] vertices, int numVertices, PrimitiveType type)
		{
			tempBuffer.SetData(ref vertices, numVertices);
			DrawBatch(tempBuffer, 0, numVertices, type);
		}

		public void DrawBatch<T>(IVertexBuffer<T> vertices,
			int firstVertex, int numVertices, PrimitiveType type)
			where T : struct
		{
			vertices.Bind();
			Context.DrawPrimitives(type, firstVertex, numVertices);
			PerfHistory.Increment("batches", 1);
		}

		public void Flush()
		{
			CurrentBatchRenderer = null;
		}

		// Read only the requested world region for effects that must blend against existing pixels.
		public byte[] ReadWorldPixels(Rectangle bounds, out Rectangle sampledBounds)
		{
			if (renderType != RenderType.World)
				throw new InvalidOperationException("World pixels are only available during world rendering.");

			if (WorldUpscaleFactor <= 1)
			{
				var scale = WorldDownscaleFactor;
				var left = Math.Clamp((int)Math.Floor((double)(bounds.Left - lastWorldViewport.X) / scale), 0, worldSprite.Bounds.Width);
				var top = Math.Clamp((int)Math.Floor((double)(bounds.Top - lastWorldViewport.Y) / scale), 0, worldSprite.Bounds.Height);
				var right = Math.Clamp((int)Math.Ceiling((double)(bounds.Right - lastWorldViewport.X) / scale), left, worldSprite.Bounds.Width);
				var bottom = Math.Clamp((int)Math.Ceiling((double)(bounds.Bottom - lastWorldViewport.Y) / scale), top, worldSprite.Bounds.Height);
				sampledBounds = new Rectangle(lastWorldViewport.X + left * scale, lastWorldViewport.Y + top * scale,
					(right - left) * scale, (bottom - top) * scale);
				if (right == left || bottom == top)
					return Array.Empty<byte>();
				Flush();
				return Context.ReadPixels(Rectangle.FromLTRB(left, top, right, bottom));
			}

			// GPU-downsample only the requested sub-region from the 2x worldBuffer into a reusable 1x FBO
			// before glReadPixels so Prism/Magnetron/Chronosphere keep identical 1x readback bandwidth.
			var upscale = WorldUpscaleFactor;
			var maxW = worldSprite.Bounds.Width / upscale;
			var maxH = worldSprite.Bounds.Height / upscale;
			var left1x = Math.Clamp(bounds.Left - lastWorldViewport.X, 0, maxW);
			var top1x = Math.Clamp(bounds.Top - lastWorldViewport.Y, 0, maxH);
			var right1x = Math.Clamp(bounds.Right - lastWorldViewport.X, left1x, maxW);
			var bottom1x = Math.Clamp(bounds.Bottom - lastWorldViewport.Y, top1x, maxH);
			var w1x = right1x - left1x;
			var h1x = bottom1x - top1x;
			sampledBounds = new Rectangle(lastWorldViewport.X + left1x, lastWorldViewport.Y + top1x, w1x, h1x);
			if (w1x <= 0 || h1x <= 0)
				return Array.Empty<byte>();

			Flush();

			var reqW = Exts.NextPowerOf2(w1x);
			var reqH = Exts.NextPowerOf2(h1x);
			if (readbackBuffer == null || readbackBufferSize.Width < reqW || readbackBufferSize.Height < reqH)
			{
				var newSize = new Size(
					readbackBuffer == null ? reqW : Math.Max(readbackBufferSize.Width, reqW),
					readbackBuffer == null ? reqH : Math.Max(readbackBufferSize.Height, reqH));
				readbackBuffer?.Dispose();
				readbackBuffer = Context.CreateFrameBuffer(newSize);
				readbackBufferSize = newSize;
			}

			var hadScissor = scissorState.Count > 0;
			if (hadScissor)
				worldBuffer.DisableScissor();
			if (depthBufferEnabled)
				Context.DisableDepthBuffer();

			worldBuffer.Unbind();
			readbackBuffer.BindNoClear();

			SpriteRenderer.SetViewportParams(readbackBufferSize, 1, 0f, int2.Zero, 1);
			SpriteRenderer.SetAntialiasingPixelsPerTexel(0);
			var subSprite = new Sprite(
				worldSheet,
				new Rectangle(left1x * upscale, top1x * upscale, w1x * upscale, h1x * upscale),
				0f,
				float3.Zero,
				TextureChannel.RGBA,
				BlendMode.None);
			RgbaSpriteRenderer.DrawSprite(subSprite, float3.Zero, new float3(1f / upscale, 1f / upscale, 1f));
			Flush();

			var pixels = Context.ReadPixels(new Rectangle(0, 0, w1x, h1x));

			if (lastBufferSize.Width > 0 && lastBufferSize.Height > 0)
				SpriteRenderer.SetViewportParams(lastBufferSize, 1, 0f, int2.Zero, 1);

			readbackBuffer.Unbind();
			worldBuffer.BindNoClear();

			if (depthBufferEnabled)
				Context.EnableDepthBuffer();
			if (hadScissor)
				worldBuffer.EnableScissor(ScaleWorldScissorRect(scissorState.Peek()));

			return pixels;
		}

		Rectangle ScaleWorldScissorRect(Rectangle rect)
		{
			return Rectangle.FromLTRB(
				rect.Left * WorldUpscaleFactor / WorldDownscaleFactor,
				rect.Top * WorldUpscaleFactor / WorldDownscaleFactor,
				(rect.Right * WorldUpscaleFactor + WorldDownscaleFactor - 1) / WorldDownscaleFactor,
				(rect.Bottom * WorldUpscaleFactor + WorldDownscaleFactor - 1) / WorldDownscaleFactor);
		}

		public Size Resolution => Window.EffectiveWindowSize;
		public Size SurfaceSize => Window.SurfaceSize;
		public Size NativeResolution => Window.NativeWindowSize;
		public float WindowScale => Window.EffectiveWindowScale;
		public float NativeWindowScale => Window.NativeWindowScale;
		public GLProfile GLProfile => Window.GLProfile;
		public GLProfile[] SupportedGLProfiles => Window.SupportedGLProfiles;

		public interface IBatchRenderer { void Flush(); }

		public IBatchRenderer CurrentBatchRenderer
		{
			get => currentBatchRenderer;

			set
			{
				if (currentBatchRenderer == value)
					return;
				currentBatchRenderer?.Flush();
				currentBatchRenderer = value;
			}
		}

		public IVertexBuffer<Vertex> CreateVertexBuffer(int length)
		{
			return Context.CreateVertexBuffer(length);
		}

		public void EnableScissor(Rectangle rect)
		{
			// Must remain inside the current scissor rect
			if (scissorState.Count > 0)
				rect = Rectangle.Intersect(rect, scissorState.Peek());

			Flush();

			if (renderType == RenderType.World)
				worldBuffer.EnableScissor(ScaleWorldScissorRect(rect));
			else
				Context.EnableScissor(rect.X, rect.Y, rect.Width, rect.Height);

			scissorState.Push(rect);
		}

		public void DisableScissor()
		{
			scissorState.Pop();
			Flush();

			if (renderType == RenderType.World)
			{
				// Restore previous scissor rect
				if (scissorState.Count > 0)
					worldBuffer.EnableScissor(ScaleWorldScissorRect(scissorState.Peek()));
				else
					worldBuffer.DisableScissor();
			}
			else
			{
				// Restore previous scissor rect
				if (scissorState.Count > 0)
				{
					var rect = scissorState.Peek();
					Context.EnableScissor(rect.X, rect.Y, rect.Width, rect.Height);
				}
				else
					Context.DisableScissor();
			}
		}

		public void EnableDepthBuffer()
		{
			Flush();
			depthBufferEnabled = true;
			Context.EnableDepthBuffer();
		}

		public void DisableDepthBuffer()
		{
			Flush();
			depthBufferEnabled = false;
			Context.DisableDepthBuffer();
		}

		public void ClearDepthBuffer()
		{
			Flush();
			Context.ClearDepthBuffer();
		}

		public void EnableAntialiasingFilter()
		{
			if (renderType != RenderType.UI)
				throw new InvalidOperationException($"EndFrame called with renderType = {renderType}, expected RenderType.UI.");

			Flush();
			SpriteRenderer.SetAntialiasingPixelsPerTexel(Window.EffectiveWindowScale);
		}

		public void DisableAntialiasingFilter()
		{
			if (renderType != RenderType.UI)
				throw new InvalidOperationException($"EndFrame called with renderType = {renderType}, expected RenderType.UI.");

			Flush();
			SpriteRenderer.SetAntialiasingPixelsPerTexel(0);
		}

		public void GrabWindowMouseFocus()
		{
			Window.GrabWindowMouseFocus();
		}

		public void ReleaseWindowMouseFocus()
		{
			Window.ReleaseWindowMouseFocus();
		}

		public void SaveScreenshot(string path)
		{
			// Pull the data from the Texture directly to prevent the sheet from buffering it
			var src = screenBuffer.Texture.GetData();
			var srcWidth = screenSprite.Sheet.Size.Width;
			var destWidth = screenSprite.Bounds.Width;
			var destHeight = -screenSprite.Bounds.Height;

			ThreadPool.QueueUserWorkItem(_ =>
			{
				// Extract the screen rect from the (larger) backing surface
				var dest = new byte[4 * destWidth * destHeight];
				for (var y = 0; y < destHeight; y++)
					Array.Copy(src, 4 * y * srcWidth, dest, 4 * y * destWidth, 4 * destWidth);

				new Png(dest, SpriteFrameType.Bgra32, destWidth, destHeight).Save(path);
			});
		}

		public void Dispose()
		{
			readbackBuffer?.Dispose();
			worldBuffer?.Dispose();
			screenBuffer?.Dispose();
			WorldModelRenderer.Dispose();
			tempBuffer.Dispose();
			fontSheetBuilder?.Dispose();
			if (Fonts != null)
				foreach (var font in Fonts.Values)
					font.Dispose();
			Window.Dispose();
		}

		public void SetVSyncEnabled(bool enabled)
		{
			Window.Context.SetVSyncEnabled(enabled);
		}

		public string GetClipboardText()
		{
			return Window.GetClipboardText();
		}

		public bool SetClipboardText(string text)
		{
			return Window.SetClipboardText(text);
		}

		public string GLVersion => Context.GLVersion;

		public IFont CreateFont(byte[] data)
		{
			return WestwoodBitmapFont.Matches(data) ? new WestwoodBitmapFont(data) : platform.CreateFont(data);
		}

		public int DisplayCount => Window.DisplayCount;

		public int CurrentDisplay => Window.CurrentDisplay;
	}
}
