#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License as
 * published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.FileFormats;
using OpenRA.Mods.Common.AudioLoaders;
using OpenRA.Mods.Common.LoadScreens;
using OpenRA.Mods.Common.SpriteLoaders;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Campaign;
using OpenRA.Mods.RA2.Mods;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Network;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public partial class RA2LoadScreen : BlankLoadScreen, IMatchLoadScreen
	{
		const string Disclaimer =
			"Open ra2 is not affiliated with, endorsed by, or connected to Electronic Arts Inc. (EA) in any way.\n" +
			"No copyright infringement is intended. All rights reserved to their respective owners.";

		static readonly Dictionary<string, (string Image, string Palette, string Country, string Title, string Brief, int Side)> Countries = new()
		{
			{ "america", ("ustates", "mpls.pal", "Americans", "Para", "USA", 0) },
			{ "germany", ("germany", "mpls.pal", "Germans", "TNKD", "Germans", 0) },
			{ "england", ("ukingdom", "mpls.pal", "British", "SNIPE", "British", 0) },
			{ "france", ("france", "mpls.pal", "French", "GTGCAN", "French", 0) },
			{ "korea", ("korea", "mpls.pal", "Alliance", "BEAGLE", "Korea", 0) },
			{ "cuba", ("cuba", "mpls.pal", "Confederation", "TERROR", "Cuba", 1) },
			{ "libya", ("libya", "mpls.pal", "Africans", "DTRUCK", "Lybia", 1) },
			{ "iraq", ("iraq", "mpls.pal", "Arabs", "DESO", "Iraq", 1) },
			{ "russia", ("russia", "mpls.pal", "Russians", "TTNK", "Russia", 1) },
			{ "yuri", ("yuri", "mpyls.pal", "YuriCountry", "YURIPR", "YuriCountry", 2) },
		};

		// Yuri's Revenge ships its own per-country loading-screen palettes (loadmd.mix); the RA2
		// mpls.pal does not match the YR plates and renders them with corrupted colors.
		static readonly Dictionary<string, string> YuriCountryPalettes = new()
		{
			{ "ustates", "mplsu.pal" },
			{ "germany", "mplsg.pal" },
			{ "ukingdom", "mplsuk.pal" },
			{ "france", "mplsf.pal" },
			{ "korea", "mplsk.pal" },
			{ "cuba", "mplsc.pal" },
			{ "libya", "mplsl.pal" },
			{ "iraq", "mplsi.pal" },
			{ "russia", "mplsr.pal" },
			{ "yuri", "mpyls.pal" },
		};

		readonly Dictionary<Color, Sprite> progressBars = new();
		GameInformation.Player[] participants = Array.Empty<GameInformation.Player>();
		GameInformation.Player[] allParticipants = Array.Empty<GameInformation.Player>();
		GameInformation.Player localParticipant;
		bool match, displayedStartup;
		long startupShownAt;
		float progress;
		float displayedProgress;
		string plateName;
		Sprite plate;
		MapPreview mapPreview;
		byte[] mapPreviewRgb;
		int mapPreviewWidth, mapPreviewHeight;
		int mapPreviewLocalX, mapPreviewLocalY, mapPreviewRa2Width;
		Sprite mapPreviewSprite;
		Size mapPreviewSpriteSize;
		bool triedMapPreview;
		bool mapPreviewFromPng;
		ISpriteFrame markerFrame;
		Dictionary<Color, Sprite> markerIcons = new();
		Sprite campaignTitleBar;
		Sprite campaignLoadBar;
		Sprite campaignLoadFill;
		RA2CampaignEngineInfo campaignInfo;
		ISpriteFrame progressBarFrame;
		ImmutablePalette progressBarPalette;
		byte[] fontData;
		SheetBuilder fontSheets;
		SpriteFont font;
		int fontSize;
		float fontScale;
		WestwoodIntro intro;
		bool IsYuriMod => ModData?.Manifest.Id == "yr";

		public override void Init(ModData modData, Dictionary<string, string> info)
		{
			base.Init(modData, info);
			RA2ExternalModManager.ApplyActiveMod(modData);
			if (TryOpen("game.fnt", out var fontStream))
				using (fontStream)
					fontData = fontStream.ReadAllBytes();
		}

		bool TryOpen(string filename, out Stream stream)
		{
			if (ModData.DefaultFileSystem.TryOpen(filename, out stream))
				return true;

			Log.Write("debug", $"Missing original Red Alert 2 loading-screen asset: {filename}");
			return false;
		}

		public void BeginMatch(MapPreview map, OrderManager orderManager)
		{
			match = true;
			displayedProgress = -1f;
			mapPreview = map;
			mapPreviewRgb = null;
			mapPreviewWidth = 0;
			mapPreviewHeight = 0;
			triedMapPreview = false;
			mapPreviewFromPng = false;
			mapPreviewSprite?.Sheet.Dispose();
			mapPreviewSprite = null;
			campaignInfo = map.Status == MapStatus.Available
				? map.WorldActorInfo?.TraitInfoOrDefault<RA2CampaignEngineInfo>()
				: null;
			if (campaignInfo != null && string.IsNullOrEmpty(campaignInfo.LoadScreenImage))
				campaignInfo = null;
			participants = map.Status == MapStatus.Available
				? map.ResolveLobbyPlayers(orderManager.LobbyInfo).ToArray()
				: Array.Empty<GameInformation.Player>();
			allParticipants = participants.Where(p => p != null).ToArray();
			participants = allParticipants.Where(p => p.IsHuman).ToArray();
			localParticipant = participants.FirstOrDefault(p => p.ClientIndex == orderManager.LocalClient?.Index);
			if (progressBarFrame == null)
			{
				progressBarFrame = LoadFrame("ra2art|uibits/progbarm.shp") ?? LoadFrame("ra2|uibits/progbarm.shp");
				progressBarPalette = LoadPalette("unittem.pal");
			}

			// Retail THEME.INI maps LOADING to JANK.WAV; THEMEMD.INI maps LOADING to BULLY.WAV.
			var loadingKey = ResolveLoadingMusicKey(ModData.Manifest.Id);
			if (Game.Sound.MusicVolume > 0 &&
				(ModData.DefaultRules.Music.TryGetValue(loadingKey, out var loadingTheme) ||
					ModData.DefaultRules.Music.TryGetValue("jank", out loadingTheme)))
			{
				loadingTheme.Load(ModData.DefaultFileSystem);
				Game.Sound.PlayLoadingMusic(loadingTheme);
			}

			ShowMatchProgress(0f);
		}

		public static string ResolveLoadingMusicKey(string modId)
		{
			return string.Equals(modId, "yr", StringComparison.OrdinalIgnoreCase) ? "bullykit" : "jank";
		}

		public void ShowMatchProgress(float progress)
		{
			this.progress = progress;
			Display();
		}

		public void EndMatch()
		{
			Game.Sound.FinishLoadingMusic(displayedProgress >= 1f);
			match = false;
			campaignInfo = null;
			campaignTitleBar?.Sheet.Dispose();
			campaignTitleBar = null;
			campaignLoadBar?.Sheet.Dispose();
			campaignLoadBar = null;
			campaignLoadFill?.Sheet.Dispose();
			campaignLoadFill = null;
			participants = Array.Empty<GameInformation.Player>();
			allParticipants = Array.Empty<GameInformation.Player>();
			localParticipant = null;
			foreach (var bar in progressBars.Values)
				bar.Sheet.Dispose();
			progressBars.Clear();
			foreach (var icon in markerIcons.Values)
				icon.Sheet.Dispose();
			markerIcons.Clear();
			mapPreview = null;
			mapPreviewRgb = null;
			mapPreviewFromPng = false;
			mapPreviewSprite?.Sheet.Dispose();
			mapPreviewSprite = null;
		}

		public override void StartGame(Arguments args)
		{
			var launch = new LaunchArguments(args);
			if (Game.Renderer == null || !string.IsNullOrEmpty(launch.Map) || !string.IsNullOrEmpty(launch.Replay)
				|| !string.IsNullOrEmpty(launch.Benchmark) || launch.GetConnectEndPoint() != null || !TryOpen("ra2-westwood.bin", out var stream))
			{
				base.StartGame(args);
				return;
			}

			intro = new WestwoodIntro(this, new RA2Animation(stream), () => base.StartGame(args));
			Ui.Root.AddChild(intro);
		}

		ISpriteFrame LoadFrame(string image)
		{
			if (!TryOpen(image, out var stream))
				return null;

			using (stream)
			{
				var loader = new ShpTSLoader();
				if (!loader.TryParseSprite(stream, image, out var frames, out _) || frames.Length == 0)
					throw new InvalidDataException($"Invalid Red Alert 2 loading-screen image: {image}");
				return frames[0];
			}
		}

		ImmutablePalette LoadPalette(string palette)
		{
			if (!TryOpen(palette, out var stream))
				return null;
			return new ImmutablePalette(stream, Array.Empty<int>(), Array.Empty<int>());
		}

		static Sprite MakeSprite(ISpriteFrame frame, IPalette colors, bool transparentIndex0 = false)
		{
			var sheet = new Sheet(SheetType.BGRA, frame.Size.NextPowerOf2());
			var pixels = sheet.GetData();
			// The original SHP blitter displays the palette through a 16-bit RGB565 surface.
			for (var y = 0; y < frame.Size.Height; y++)
				for (var x = 0; x < frame.Size.Width; x++)
				{
					var index = frame.Data[y * frame.Size.Width + x];
					var dest = 4 * (y * sheet.Size.Width + x);
					if (transparentIndex0 && index == 0)
					{
						pixels[dest] = 0;
						pixels[dest + 1] = 0;
						pixels[dest + 2] = 0;
						pixels[dest + 3] = 0;
						continue;
					}

					var color = colors[index];
					pixels[dest] = Expand5((byte)color);
					pixels[dest + 1] = (byte)(color >> 8);
					pixels[dest + 2] = Expand5((byte)(color >> 16));
					pixels[dest + 3] = 255;
				}

			sheet.ReleaseBuffer();
			return new Sprite(sheet, new Rectangle(int2.Zero, frame.Size), TextureChannel.RGBA);
		}

		static byte Expand5(byte value) => (byte)((value & 0xF8) | (value >> 5));

		static byte Expand6(byte value) => (byte)((value & 0xFC) | (value >> 6));

		void LoadMapPreview()
		{
			if (triedMapPreview)
				return;

			triedMapPreview = true;
			if (!IsYuriMod || mapPreview?.Package == null)
				return;

			using (var stream = mapPreview.Package.GetStream("preview.raw"))
			{
				if (stream != null)
				{
					var data = stream.ReadAllBytes();
					if (data.Length >= 20)
					{
						var w = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0, 4));
						var h = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4, 4));
						if (w > 0 && h > 0 && data.Length >= 20 + w * h * 3)
						{
							mapPreviewWidth = w;
							mapPreviewHeight = h;
							mapPreviewLocalX = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8, 4));
							mapPreviewLocalY = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12, 4));
							mapPreviewRa2Width = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16, 4));
							mapPreviewRgb = data.AsSpan(20, w * h * 3).ToArray();
							return;
						}
					}
				}
			}

			// Converted and OpenRA-format maps carry no [PreviewPack] raster; fall back to their bounds-cropped map.png minimap.
			using var pngStream = mapPreview.Package.GetStream("map.png");
			if (pngStream == null)
				return;

			Png png;
			try
			{
				png = new Png(pngStream);
			}
			catch (Exception)
			{
				return;
			}

			if (png.Width <= 0 || png.Height <= 0 || png.Data == null)
				return;

			var pixels = png.Width * png.Height;
			var rgb = new byte[pixels * 3];
			for (var i = 0; i < pixels; i++)
			{
				byte r, g, b;
				switch (png.Type)
				{
					case SpriteFrameType.Indexed8:
						if (png.Palette == null || png.Data[i] >= png.Palette.Length)
							return;
						var c = png.Palette[png.Data[i]];
						r = c.R; g = c.G; b = c.B;
						break;
					case SpriteFrameType.Rgb24:
						r = png.Data[i * 3]; g = png.Data[i * 3 + 1]; b = png.Data[i * 3 + 2];
						break;
					case SpriteFrameType.Bgra32:
						b = png.Data[i * 4]; g = png.Data[i * 4 + 1]; r = png.Data[i * 4 + 2];
						break;
					default:
						r = png.Data[i * 4]; g = png.Data[i * 4 + 1]; b = png.Data[i * 4 + 2];
						break;
				}

				rgb[i * 3] = r;
				rgb[i * 3 + 1] = g;
				rgb[i * 3 + 2] = b;
			}

			mapPreviewWidth = png.Width;
			mapPreviewHeight = png.Height;
			mapPreviewRgb = rgb;
			mapPreviewFromPng = true;
		}

		// Original gamemd: YR draws the map's [PreviewPack] raster fitted into the plate panel.
		void DrawMapPreview(Renderer renderer, float2 origin, float scale)
		{
			LoadMapPreview();
			if (mapPreviewRgb == null)
				return;

			// gamemd destination rects (screen px): 640x480, 800x600, 1024x768.
			int bx = 499, by = 379, bw = 216, bh = 166;
			if ((int)plate.Size.X < 800)
			{
				bx = 385;
				by = 270;
				bw = 200;
				bh = 200;
			}

			var s = Math.Min(1000 * bh / mapPreviewHeight, 1000 * bw / mapPreviewWidth);
			var scaledW = mapPreviewWidth * s / 1000;
			var scaledH = mapPreviewHeight * s / 1000;
			if (scaledW <= 0 || scaledH <= 0)
				return;

			// DDraw blits the scaled surface into (bw - 2*offX) x (bh - 2*offY), so even margins round up the drawn size.
			var offX = (bw - scaledW) / 2;
			var offY = (bh - scaledH) / 2;
			var outW = bw - 2 * offX;
			var outH = bh - 2 * offY;

			if (mapPreviewSprite == null || mapPreviewSpriteSize != new Size(outW, outH))
			{
				mapPreviewSprite?.Sheet.Dispose();
				var sheet = new Sheet(SheetType.BGRA, new Size(outW, outH).NextPowerOf2());
				var pixels = sheet.GetData();
				for (var y = 0; y < outH; y++)
				{
					var sy = y * mapPreviewHeight / outH;
					for (var x = 0; x < outW; x++)
					{
						var sx = x * mapPreviewWidth / outW;
						var src = (sy * mapPreviewWidth + sx) * 3;
						var dest = 4 * (y * sheet.Size.Width + x);
						pixels[dest] = Expand5(mapPreviewRgb[src + 2]);
						pixels[dest + 1] = Expand6(mapPreviewRgb[src + 1]);
						pixels[dest + 2] = Expand5(mapPreviewRgb[src]);
						pixels[dest + 3] = 255;
					}
				}

				sheet.ReleaseBuffer();
				mapPreviewSprite = new Sprite(sheet, new Rectangle(0, 0, outW, outH), TextureChannel.RGBA);
				mapPreviewSpriteSize = new Size(outW, outH);
			}

			renderer.RgbaSpriteRenderer.DrawSprite(mapPreviewSprite, origin + scale * new float2(bx + offX, by + offY), scale);
			DrawMapMarkers(renderer, origin, scale, bx + offX, by + offY, outW, outH);
		}

		// Original gamemd: 12x12 mmpb.shp icon in each occupied player's color at their start cell.
		void DrawMapMarkers(Renderer renderer, float2 origin, float scale, int destX, int destY, int outW, int outH)
		{
			if (allParticipants == null || allParticipants.Length == 0 || mapPreview.SpawnPoints == null)
				return;

			foreach (var p in allParticipants)
			{
				// SpawnPoint is 1-based (1..SpawnPoints.Length); 0 means random/assigned above.
				var spawnIndex = p.SpawnPoint - 1;
				if (spawnIndex < 0 || spawnIndex >= mapPreview.SpawnPoints.Length)
					continue;

				var uv = mapPreview.SpawnPoints[spawnIndex].ToMPos(MapGridType.RectangularIsometric);

				// FinalAlert bakes a 4x4 red flag at (2*(u-localX)-1, (v-2*localY)/2-1); the icon is centered on it.
				// The map.png fallback is the bounds-cropped isometric minimap: 2 px per cell column, 1 px per row.
				int anchorX, anchorY;
				if (mapPreviewFromPng)
				{
					anchorX = 2 * (uv.U - mapPreview.Bounds.Left) + ((uv.V & 1) == 1 ? 1 : 0);
					anchorY = uv.V - mapPreview.Bounds.Top;
				}
				else
				{
					anchorX = 2 * (uv.U - mapPreviewLocalX) + 1;
					anchorY = (uv.V - 2 * mapPreviewLocalY) / 2 + 1;
				}

				if (!markerIcons.TryGetValue(p.Color, out var icon))
				{
					if (markerFrame == null)
						markerFrame = LoadFrame("mmpb.shp");
					if (markerFrame == null || progressBarPalette == null)
						return;
					var remap = new MarkerColorRemap(p.Color);
					icon = MakeSprite(markerFrame, new ImmutablePalette(progressBarPalette, remap));
					markerIcons.Add(p.Color, icon);
				}

				var px = destX + (int)MathF.Floor(anchorX * (float)outW / mapPreviewWidth) - 6;
				var py = destY + (int)MathF.Floor(anchorY * (float)outH / mapPreviewHeight) - 6;
				renderer.RgbaSpriteRenderer.DrawSprite(icon, origin + scale * new float2(px, py), scale);
			}
		}

		void LoadPlate(string image, string palette)
		{
			if (image == plateName)
				return;

			plateName = image;
			plate?.Sheet.Dispose();
			plate = null;
			var frame = LoadFrame(image);
			var colors = frame != null ? LoadPalette(palette) : null;
			if (colors != null)
				plate = MakeSprite(frame, colors);
		}

		public override void Display()
		{
			var renderer = Game.Renderer;
			if (renderer == null || (match ? progress == displayedProgress : displayedStartup))
				return;

			renderer.BeginUI();
			if (match)
				DrawMatch(renderer);
			else if (!IsYuriMod)
				DrawStartup(renderer);
			renderer.EndFrame(new NullInputHandler());
			displayedProgress = progress;
			if (!match)
			{
				displayedStartup = true;
				startupShownAt = Game.RunTime;
			}
		}

		static bool UseSmallPlate(Renderer renderer)
		{
			var size = renderer.SurfaceSize;
			return size.Width < 800 || size.Height < 600;
		}

		static (float2 Origin, float Scale) Placement(Renderer renderer, Sprite sprite, float maximumScale = 1)
		{
			var size = renderer.SurfaceSize;
			var scale = Math.Min(maximumScale, Math.Min(size.Width / sprite.Size.X, size.Height / sprite.Size.Y));
			var origin = new float2(MathF.Floor((size.Width - scale * sprite.Size.X) / 2), MathF.Floor((size.Height - scale * sprite.Size.Y) / 2));
			return (origin / renderer.WindowScale, scale / renderer.WindowScale);
		}

		bool SetFont(Renderer renderer, float scale)
		{
			if (fontData == null)
				return false;

			var size = Math.Max(1, (int)Math.Round(16 * scale));
			if (font == null || fontSize != size || fontScale != renderer.WindowScale)
			{
				font?.Dispose();
				fontSheets?.Dispose();
				fontSheets = new SheetBuilder(SheetType.BGRA, 512);
				fontSize = size;
				fontScale = renderer.WindowScale;
				font = new SpriteFont("game.fnt", fontData, size, size, fontScale, fontSheets);
			}

			return true;
		}

		string Text(string key) => RA2ExternalModManager.ActiveStrings.TryGetValue(key, out var val) ? val : "";

		void DrawStartup(Renderer renderer)
		{
			if (IsYuriMod)
			{
				var plateImage = UseSmallPlate(renderer) && ModData.DefaultFileSystem.Exists("glssmd.shp") ? "glssmd.shp" : "glslmd.shp";
				LoadPlate(plateImage, "glsmd.pal");
				if (plate == null)
					return;

				var (yrOrigin, yrScale) = Placement(renderer, plate, 2.5f);
				if (yrScale * renderer.WindowScale > 1f)
					plate.Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Linear;
				renderer.RgbaSpriteRenderer.DrawSprite(plate, yrOrigin, yrScale);
				if (!SetFont(renderer, yrScale * 0.68f))
					return;

				var plateW = plate.Size.X * yrScale;
				var plateH = plate.Size.Y * yrScale;
				var yrCopyright = Text("TXT_COPYRIGHT");
				var yrBrand = Text("GUI:WWBrand");
				void DrawYrRight(string text, float offsetBottom) => font.DrawText(
					text,
					new float2(yrOrigin.X + plateW - 14 * yrScale - font.Measure(text).X, yrOrigin.Y + plateH - offsetBottom * yrScale),
					Color.White);
				font.DrawText(Text("GUI:LoadingEx"), yrOrigin + yrScale * new float2(10, 10), Color.White);
				DrawYrRight(yrCopyright, 36);
				DrawYrRight(yrBrand, 20);

				var yrRightW = Math.Max(font.Measure(yrCopyright).X, font.Measure(yrBrand).X);
				var yrMaxDisclaimerW = Math.Max(1, (int)Math.Floor(plateW - 36 * yrScale - yrRightW));
				var yrDisclaimerLines = WidgetUtils.WrapText(Disclaimer, yrMaxDisclaimerW, font).Split('\n');
				for (var i = 0; i < yrDisclaimerLines.Length; i++)
				{
					var y = 20 + (yrDisclaimerLines.Length - 1 - i) * 16;
					font.DrawText(yrDisclaimerLines[i], new float2(yrOrigin.X + 14 * yrScale, yrOrigin.Y + plateH - y * yrScale), Color.White);
				}

				return;
			}

			LoadPlate(UseSmallPlate(renderer) ? "glss.shp" : "glsl.shp", "gls.pal");
			if (plate == null)
				return;

			var (origin, scale) = Placement(renderer, plate);
			renderer.RgbaSpriteRenderer.DrawSprite(plate, origin, scale);
			if (!SetFont(renderer, scale))
				return;

			var size = renderer.SurfaceSize;
			var pixel = 1 / renderer.WindowScale;
			var copyright = Text("TXT_COPYRIGHT");
			var brand = Text("GUI:WWBrand");
			void DrawRight(string text, int y) => font.DrawText(text, new float2((size.Width - 50) * pixel - font.Measure(text).X, (size.Height - y) * pixel), Color.White);
			font.DrawText(Text("GUI:LoadingEx"), new float2(10, 10) * pixel, Color.White);
			DrawRight(copyright, 60);
			DrawRight(brand, 40);

			var rightWidth = Math.Max(font.Measure(copyright).X, font.Measure(brand).X);
			var maxDisclaimerWidth = Math.Max(1, (int)Math.Floor((size.Width - 140) * pixel - rightWidth));
			var disclaimerLines = WidgetUtils.WrapText(Disclaimer, maxDisclaimerWidth, font).Split('\n');
			for (var i = 0; i < disclaimerLines.Length; i++)
			{
				var y = 40 + (disclaimerLines.Length - 1 - i) * 20;
				font.DrawText(disclaimerLines[i], new float2(50 * pixel, (size.Height - y) * pixel), Color.White);
			}
		}

		(string Image, string Palette, string Country, string Title, string Brief, int Side, string SideId, string DisplayNameFallback, string DescriptionFallback) ResolveCountryLoadScreen(string factionId)
		{
			if (!string.IsNullOrEmpty(factionId) && Countries.TryGetValue(factionId, out var builtIn))
			{
				var builtInSide = builtIn.Side == 1 ? "Soviets" : builtIn.Side == 2 ? "Yuri" : "Allies";
				var palette = IsYuriMod && YuriCountryPalettes.TryGetValue(builtIn.Image, out var yrPalette) ? yrPalette : builtIn.Palette;
				return (builtIn.Image, palette, builtIn.Country, builtIn.Title, builtIn.Brief, builtIn.Side, builtInSide, null, null);
			}

			if (!string.IsNullOrEmpty(factionId) && RA2SideRegistry.TryGetCountry(factionId, out var dyn))
			{
				var sideIdx = RA2SideRegistry.GetSideIndex(dyn.SideId);
				var img = !string.IsNullOrWhiteSpace(dyn.LoadScreenImage) ? dyn.LoadScreenImage : dyn.InternalName;
				var pal = !string.IsNullOrWhiteSpace(dyn.LoadScreenPalette) ? dyn.LoadScreenPalette : "mpls.pal";
				var briefKey = !string.IsNullOrWhiteSpace(dyn.LoadScreenBriefKey) ? dyn.LoadScreenBriefKey : dyn.IniName;
				if (briefKey.StartsWith("LoadBrief:", StringComparison.OrdinalIgnoreCase))
					briefKey = briefKey["LoadBrief:".Length..];
				return (img, pal, dyn.IniName, dyn.LoadScreenTitleKey ?? dyn.IniName, briefKey, sideIdx, dyn.SideId, dyn.DisplayName, dyn.Description);
			}

			return default;
		}

		void DrawMatch(Renderer renderer)
		{
			if (campaignInfo != null)
			{
				DrawCampaignMatch(renderer);
				return;
			}

			var small = UseSmallPlate(renderer);
			var country = ResolveCountryLoadScreen(localParticipant?.FactionId ?? "");
			var countryImage = country.Image ?? "obs";
			var platePalette = country.Palette ?? "mplsobs.pal";
			var candidate = $"ls{(small ? 640 : 800)}{countryImage}.shp";
			if (small && !ModData.DefaultFileSystem.Exists(candidate))
				candidate = $"ls800{countryImage}.shp";
			if (!ModData.DefaultFileSystem.Exists(candidate))
			{
				// Custom mod country without a custom loading plate falls back safely to observer plate
				candidate = small && ModData.DefaultFileSystem.Exists("ls640obs.shp") ? "ls640obs.shp" : "ls800obs.shp";
				platePalette = "mplsobs.pal";
			}

			LoadPlate(candidate, platePalette);

			if (plate == null)
				return;

			var (origin, scale) = Placement(renderer, plate);
			renderer.RgbaSpriteRenderer.DrawSprite(plate, origin, scale);
			DrawMapPreview(renderer, origin, scale);
			if (SetFont(renderer, scale))
				DrawLabels(renderer, origin, scale, small, country);
		}

		void DrawCampaignMatch(Renderer renderer)
		{
			var isSoviet = campaignInfo.CampaignSide.Equals("Soviets", StringComparison.OrdinalIgnoreCase);
			var pal = !string.IsNullOrEmpty(campaignInfo.LoadScreenPalette)
				? campaignInfo.LoadScreenPalette
				: (isSoviet ? "ldscrns.pal" : "ldscrna.pal");
			LoadPlate(campaignInfo.LoadScreenImage, pal);
			if (plate == null)
				return;

			if (campaignTitleBar == null)
			{
				var tf = LoadFrame("ttlbr800.shp");
				var tp = tf != null ? LoadPalette("ldscrn.pal") : null;
				if (tp != null)
					campaignTitleBar = MakeSprite(tf, tp);
			}

			if (campaignLoadBar == null)
			{
				var lf = LoadFrame("spldbrl.shp");
				var lp = lf != null ? LoadPalette("spldbr.pal") : null;
				if (lp != null)
					campaignLoadBar = MakeSprite(lf, lp);
			}

			if (campaignLoadFill == null)
			{
				var ff = LoadFrame("spldbr.shp");
				var fp = ff != null ? LoadPalette("spldbr.pal") : null;
				if (fp != null)
					campaignLoadFill = MakeSprite(ff, fp, transparentIndex0: true);
			}

			// Exact original 800x600 campaign load layout: 40 (TTLBR800) + 520 (LS800*) + 40 (SPLDBRL)
			var size = renderer.SurfaceSize;
			var scale = Math.Min(1f, Math.Min(size.Width / 800f, size.Height / 600f));
			var origin = new float2(MathF.Floor((size.Width - scale * 800f) / 2), MathF.Floor((size.Height - scale * 600f) / 2)) / renderer.WindowScale;
			var uiScale = scale / renderer.WindowScale;
			float2 Pt(float x, float y) => origin + uiScale * new float2(x, y);

			if (campaignTitleBar != null)
				renderer.RgbaSpriteRenderer.DrawSprite(campaignTitleBar, Pt(0, 0), uiScale);
			renderer.RgbaSpriteRenderer.DrawSprite(plate, Pt(0, 40), uiScale);
			if (campaignLoadBar != null)
				renderer.RgbaSpriteRenderer.DrawSprite(campaignLoadBar, Pt(0, 560), uiScale);

			// Exact RA2 1.006 campaign progress bar (SPLDBR.SHP + SPLDBR.PAL, 456x25):
			// (GetBarPos 800x600: +164,+7) + (+5,+2) + (+3,+3) = (172, 572).
			if (campaignLoadFill != null)
			{
				var filled = (int)(campaignLoadFill.Bounds.Width * Math.Clamp(progress, 0f, 1f));
				if (filled > 0)
				{
					var clipped = new Sprite(campaignLoadFill.Sheet, new Rectangle(0, 0, filled, campaignLoadFill.Bounds.Height), TextureChannel.RGBA);
					renderer.RgbaSpriteRenderer.DrawSprite(clipped, Pt(172, 572), uiScale);
				}
			}

			if (!SetFont(renderer, uiScale))
				return;

			var title = campaignInfo.LoadMessage ?? "";
			if (!string.IsNullOrEmpty(title))
			{
				var tw = font.Measure(title).X / uiScale;
				font.DrawText(title, Pt((800f - tw) / 2f, 12), Color.FromArgb(255, 255, 0));
			}

			var brief = (campaignInfo.LoadBriefing ?? "").Replace("\\n", "\n");
			if (!string.IsNullOrEmpty(brief))
			{
				var bx = Math.Max(16, campaignInfo.BriefLocX);
				var by = 40 + Math.Max(12, campaignInfo.BriefLocY);
				var wrapped = WidgetUtils.WrapText(brief, (int)(uiScale * 340), font);
				var m = font.Measure(wrapped);
				renderer.RgbaColorRenderer.FillRect(Pt(bx - 6, by - 4), Pt(bx + m.X / uiScale + 8, by + m.Y / uiScale + 6), Color.FromArgb(170, Color.Black));
				font.DrawText(wrapped, Pt(bx, by), isSoviet ? Color.FromArgb(255, 210, 180) : Color.FromArgb(210, 235, 255));
			}
		}

		void DrawLabels(Renderer renderer, float2 origin, float scale, bool small,
			(string Image, string Palette, string Country, string Title, string Brief, int Side, string SideId, string DisplayNameFallback, string DescriptionFallback) country)
		{
			float2 Point(float x, float y) => origin + scale * new float2(x, y);
			void Draw(string text, float x, float y, Color color) => font.DrawText(text, Point(x, y), color);
			float Width(string text) => font.Measure(text).X / scale;

			var color = country.Image == null
				? Color.White
				: RA2SideRegistry.GetLoadScreenTextColor(country.SideId);
			var left = small ? 16 : 20;
			if (country.Image != null)
			{
				var titleText = Text("Name:" + country.Title);
				if (string.IsNullOrWhiteSpace(titleText))
					titleText = country.DisplayNameFallback ?? country.Title ?? "";
				Draw(titleText.ToUpperInvariant(), left, small ? 72 : 90, Color.Black);

				var rawBrief = Text("LoadBrief:" + country.Brief);
				if (string.IsNullOrWhiteSpace(rawBrief))
					rawBrief = (country.DescriptionFallback ?? "").Replace("\\n", "\n");
				var briefing = WidgetUtils.WrapText(rawBrief, (int)(scale * (small ? 318 : 398)), font);
				Draw(briefing, left, small ? 125 : 157, color);

				var name = Text("Name:" + country.Country);
				if (string.IsNullOrWhiteSpace(name))
					name = country.DisplayNameFallback ?? country.Country ?? "";
				var right = small ? 585 : 735;
				var bottom = small ? 436 : 545;
				renderer.RgbaColorRenderer.FillRect(Point(right - Width(name) - 3, bottom - 4), Point(right + 3, bottom + 20), Color.FromArgb(160, Color.Black));
				Draw(name, right - Width(name), bottom, color);
			}

			Draw(Text("GUI:LoadingEx"), left, small ? 234 : 299, color);
			var y = small ? 256 : 321;
			var rowWidth = small ? 326 : 406;
			foreach (var participant in participants)
			{
				renderer.RgbaColorRenderer.FillRect(Point(left - 4, y), Point(left - 4 + rowWidth, y + 26), Color.FromArgb(96, Color.Black));
				var tint = participant.Color;
				DrawProgressBar(renderer, Point(left + 1, y + 8), scale, tint, participant == localParticipant ? progress : 0);

				var flagName = RA2IngameFrameWidget.ResolveFlagImageName(participant.FactionId);
				var flag = ChromeProvider.TryGetImage("ra2-skirmish-flags", flagName);
				if (flag != null)
					renderer.RgbaSpriteRenderer.DrawSprite(flag, Point(left + 97, y + 1), scale);

				Draw(WidgetUtils.TruncateText(participant.Name, (int)(scale * (rowWidth - 153)), font), left + 153, y + 5, tint);
				y += 26;
			}
		}

		void DrawProgressBar(Renderer renderer, float2 position, float scale, Color tint, float fraction)
		{
			if (progressBarFrame == null || progressBarPalette == null)
				return;

			var size = progressBarFrame.Size;
			var width = size.Width + 6;
			var height = size.Height + 6;
			void Fill(int x, int y, int w, int h) => renderer.RgbaColorRenderer.FillRect(
				position + scale * new float2(x, y), position + scale * new float2(x + w, y + h), tint);
			Fill(0, 0, width, 1);
			Fill(0, height - 1, width, 1);
			Fill(0, 1, 1, height - 2);
			Fill(width - 1, 1, 1, height - 2);

			var filled = (int)(size.Width * fraction);
			if (filled == 0)
				return;

			if (!progressBars.TryGetValue(tint, out var bar))
			{
				var remap = new PlayerColorRemap(Enumerable.Range(16, 16).ToArray(), tint);
				bar = MakeSprite(progressBarFrame, new ImmutablePalette(progressBarPalette, remap));
				progressBars.Add(tint, bar);
			}

			var clipped = new Sprite(bar.Sheet, new Rectangle(0, 0, filled, size.Height), TextureChannel.RGBA);
			renderer.RgbaSpriteRenderer.DrawSprite(clipped, position + scale * new float2(3, 3), scale);
		}

		// mmpb uses ramp indices 16..31; the native RA2 preset ramp covers 16..30 and the rim (31) is always black.
		sealed class MarkerColorRemap : IPaletteRemap
		{
			readonly RA2NativePresetRemap inner;
			public MarkerColorRemap(Color color)
			{
				inner = new RA2NativePresetRemap(Enumerable.Range(16, 15).ToArray(), color, true);
			}

			public Color GetRemappedColor(Color original, int index)
			{
				if (index == 31)
					return Color.FromArgb(original.A, 0, 0, 0);
				return inner.GetRemappedColor(original, index);
			}
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				intro?.Parent.RemoveChild(intro);
				plate?.Sheet.Dispose();
				mapPreviewSprite?.Sheet.Dispose();
				foreach (var bar in progressBars.Values)
					bar.Sheet.Dispose();
				progressBars.Clear();
				foreach (var icon in markerIcons.Values)
					icon.Sheet.Dispose();
				markerIcons.Clear();
				campaignTitleBar?.Sheet.Dispose();
				campaignLoadBar?.Sheet.Dispose();
				campaignLoadFill?.Sheet.Dispose();
				font?.Dispose();
				fontSheets?.Dispose();
			}

			base.Dispose(disposing);
		}
	}
}
