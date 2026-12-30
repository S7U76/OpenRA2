#region Copyright & License Information
/*
 * Copyright (c) 2026 Sami Saad (S7U76) - OpenRA2 Launcher
 * Source code is licensed under the GNU General Public License v3.0 (see LICENSE).
 * Launcher icon/branding assets (Assets/openra2-icon.*) are All Rights Reserved (see BRANDING.md).
 */
#endregion

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace OpenRA.RA2Launcher;

public enum RadarHoverTheme
{
	None,
	RedAlert2,
	YurisRevenge
}

public sealed class TacticalRadarOverlay : Control
{
	// Exact pixel coordinates in the 1344x756 background asset.
	const double BgWidth = 1344.0;
	const double BgHeight = 756.0;
	const double RadarCenterX = 671.5;
	const double RadarCenterY = 378.5;
	const double RadarInnerRadius = 148.0;
	const double EmblemCropX = 520.0;
	const double EmblemCropY = 227.0;
	const double EmblemCropSize = 304.0;
	const double SweepConeDegrees = 74.0;

	struct RadarBlip
	{
		public float AngleDeg;
		public float RadiusNorm;
		public float Ping;
	}

	readonly DispatcherTimer frameTimer;
	readonly Stopwatch clock = new();
	readonly RadarBlip[] blips;
	readonly ConicGradientBrush sweepBrush;
	readonly GradientStop stopTailStart;
	readonly GradientStop stopTailMid;
	readonly GradientStop stopNearLead;
	readonly GradientStop stopLeadEdge;
	readonly GradientStop stopCutoff;
	readonly RadialGradientBrush ra2AmbientBrush;
	readonly GradientStop ra2AmbientCenter;
	readonly RadialGradientBrush yrAmbientBrush;
	readonly GradientStop yrAmbientCenter;

	double lastElapsedSeconds;
	float sweepAngleDeg = 42f;
	float ra2Mix;
	float yrMix;
	RadarHoverTheme targetTheme = RadarHoverTheme.None;

	public Bitmap? EmblemBitmap { get; set; }

	public TacticalRadarOverlay()
	{
		IsHitTestVisible = false;

		blips =
		[
			new RadarBlip { AngleDeg = 28f, RadiusNorm = 0.77f, Ping = 0.65f },
			new RadarBlip { AngleDeg = 72f, RadiusNorm = 0.84f, Ping = 0.15f },
			new RadarBlip { AngleDeg = 128f, RadiusNorm = 0.74f, Ping = 0f },
			new RadarBlip { AngleDeg = 214f, RadiusNorm = 0.81f, Ping = 0f },
			new RadarBlip { AngleDeg = 262f, RadiusNorm = 0.71f, Ping = 0f },
			new RadarBlip { AngleDeg = 322f, RadiusNorm = 0.76f, Ping = 0.35f }
		];

		const double ConeFrac = SweepConeDegrees / 360.0;
		stopTailStart = new GradientStop(Color.FromArgb(0, 115, 205, 250), 0.0);
		stopTailMid = new GradientStop(Color.FromArgb(44, 115, 205, 250), ConeFrac * 0.48);
		stopNearLead = new GradientStop(Color.FromArgb(118, 140, 218, 255), ConeFrac * 0.86);
		stopLeadEdge = new GradientStop(Color.FromArgb(182, 224, 245, 255), ConeFrac * 0.992);
		stopCutoff = new GradientStop(Color.FromArgb(0, 115, 205, 250), Math.Min(1.0, ConeFrac + 0.004));

		sweepBrush = new ConicGradientBrush
		{
			Center = RelativePoint.Center,
			GradientStops =
			[
				stopTailStart,
				stopTailMid,
				stopNearLead,
				stopLeadEdge,
				stopCutoff,
				new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0)
			]
		};

		ra2AmbientCenter = new GradientStop(Color.FromArgb(0, 225, 38, 52), 0.0);
		ra2AmbientBrush = new RadialGradientBrush
		{
			Center = new RelativePoint(0.26, 0.52, RelativeUnit.Relative),
			GradientOrigin = new RelativePoint(0.26, 0.52, RelativeUnit.Relative),
			RadiusX = new RelativeScalar(0.40, RelativeUnit.Relative),
			RadiusY = new RelativeScalar(0.48, RelativeUnit.Relative),
			GradientStops =
			[
				ra2AmbientCenter,
				new GradientStop(Color.FromArgb(0, 225, 38, 52), 1.0)
			]
		};

		yrAmbientCenter = new GradientStop(Color.FromArgb(0, 116, 84, 255), 0.0);
		yrAmbientBrush = new RadialGradientBrush
		{
			Center = new RelativePoint(0.74, 0.52, RelativeUnit.Relative),
			GradientOrigin = new RelativePoint(0.74, 0.52, RelativeUnit.Relative),
			RadiusX = new RelativeScalar(0.40, RelativeUnit.Relative),
			RadiusY = new RelativeScalar(0.48, RelativeUnit.Relative),
			GradientStops =
			[
				yrAmbientCenter,
				new GradientStop(Color.FromArgb(0, 116, 84, 255), 1.0)
			]
		};

		frameTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, OnFrameTick);
	}

	public void SetHoverTheme(RadarHoverTheme theme)
	{
		targetTheme = theme;
	}

	protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnAttachedToVisualTree(e);
		clock.Restart();
		lastElapsedSeconds = 0;
		frameTimer.Start();
	}

	protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
	{
		frameTimer.Stop();
		clock.Stop();
		base.OnDetachedFromVisualTree(e);
	}

	void OnFrameTick(object? sender, EventArgs e)
	{
		if (!IsVisible || (TopLevel.GetTopLevel(this) is Window win && win.WindowState == WindowState.Minimized))
		{
			lastElapsedSeconds = clock.Elapsed.TotalSeconds;
			return;
		}

		var now = clock.Elapsed.TotalSeconds;
		var dt = (float)Math.Clamp(now - lastElapsedSeconds, 0.0, 0.08);
		lastElapsedSeconds = now;
		if (dt <= 0f)
			return;

		// Smoothly crossfade hover faction weights (~0.32s transition).
		var blendStep = 1f - MathF.Exp(-dt * 6.0f);
		var targetRa2 = targetTheme == RadarHoverTheme.RedAlert2 ? 1f : 0f;
		var targetYr = targetTheme == RadarHoverTheme.YurisRevenge ? 1f : 0f;
		ra2Mix += (targetRa2 - ra2Mix) * blendStep;
		yrMix += (targetYr - yrMix) * blendStep;

		var hoverIntensity = MathF.Max(ra2Mix, yrMix);
		var speedDegPerSec = 54f + 28f * hoverIntensity;
		var prevAngle = sweepAngleDeg;
		sweepAngleDeg = (sweepAngleDeg + speedDegPerSec * dt) % 360f;

		// Update phosphor target blips when the leading radar line sweeps across them.
		for (var i = 0; i < blips.Length; i++)
		{
			blips[i].Ping = MathF.Max(0f, blips[i].Ping - dt * 0.42f);
			if (AngleCrossedClockwise(prevAngle, sweepAngleDeg, blips[i].AngleDeg))
				blips[i].Ping = 1f;
		}

		InvalidateVisual();
	}

	static bool AngleCrossedClockwise(float prev, float curr, float target)
	{
		if (curr >= prev)
			return target > prev && target <= curr;

		return target > prev || target <= curr;
	}

	public override void Render(DrawingContext context)
	{
		var bounds = Bounds;
		if (bounds.Width <= 1 || bounds.Height <= 1)
			return;

		// 1. Subtle dynamic left/right ambient world-map bloom on card hover.
		if (ra2Mix > 0.008f)
		{
			ra2AmbientCenter.Color = Color.FromArgb((byte)Math.Clamp((int)(ra2Mix * 64f), 0, 255), 228, 36, 48);
			context.FillRectangle(ra2AmbientBrush, new Rect(0, 0, bounds.Width, bounds.Height));
		}

		if (yrMix > 0.008f)
		{
			yrAmbientCenter.Color = Color.FromArgb((byte)Math.Clamp((int)(yrMix * 68f), 0, 255), 118, 84, 255);
			context.FillRectangle(yrAmbientBrush, new Rect(0, 0, bounds.Width, bounds.Height));
		}

		// Compute UniformToFill mapping matching LauncherBgImage.
		var scale = Math.Max(bounds.Width / BgWidth, bounds.Height / BgHeight);
		var offsetX = (bounds.Width - BgWidth * scale) * 0.5;
		var offsetY = (bounds.Height - BgHeight * scale) * 0.5;

		var cx = offsetX + RadarCenterX * scale;
		var cy = offsetY + RadarCenterY * scale;
		var radius = RadarInnerRadius * scale;
		var center = new Point(cx, cy);

		// Blend active radar color: Tactical Steel-Cyan (idle) <-> Crimson (RA2) <-> Psychic Violet (YR).
		var idleMix = MathF.Max(0f, 1f - ra2Mix - yrMix);
		var totalMix = MathF.Max(0.001f, idleMix + ra2Mix + yrMix);
		var wIdle = idleMix / totalMix;
		var wRa2 = ra2Mix / totalMix;
		var wYr = yrMix / totalMix;

		var beamR = (byte)Math.Clamp((int)(110f * wIdle + 244f * wRa2 + 144f * wYr), 0, 255);
		var beamG = (byte)Math.Clamp((int)(204f * wIdle + 54f * wRa2 + 92f * wYr), 0, 255);
		var beamB = (byte)Math.Clamp((int)(250f * wIdle + 68f * wRa2 + 255f * wYr), 0, 255);

		var coreR = (byte)Math.Clamp((int)(224f * wIdle + 255f * wRa2 + 236f * wYr), 0, 255);
		var coreG = (byte)Math.Clamp((int)(246f * wIdle + 218f * wRa2 + 226f * wYr), 0, 255);
		var coreB = (byte)Math.Clamp((int)(255f * wIdle + 224f * wRa2 + 255f * wYr), 0, 255);

		var hoverBoost = 1f + 0.18f * MathF.Max(ra2Mix, yrMix);
		stopTailStart.Color = Color.FromArgb(0, beamR, beamG, beamB);
		stopTailMid.Color = Color.FromArgb((byte)Math.Clamp((int)(42f * hoverBoost), 0, 255), beamR, beamG, beamB);
		stopNearLead.Color = Color.FromArgb((byte)Math.Clamp((int)(114f * hoverBoost), 0, 255), beamR, beamG, beamB);
		stopLeadEdge.Color = Color.FromArgb((byte)Math.Clamp((int)(178f * hoverBoost), 0, 255), coreR, coreG, coreB);
		stopCutoff.Color = Color.FromArgb(0, beamR, beamG, beamB);

		// 2. Draw rotating conical sweep inside the inner radar screen.
		sweepBrush.Angle = sweepAngleDeg - SweepConeDegrees;
		context.DrawEllipse(sweepBrush, null, center, radius, radius);

		// 3. Draw glowing CRT phosphor target blips.
		for (var i = 0; i < blips.Length; i++)
		{
			var ping = blips[i].Ping;
			if (ping <= 0.01f)
				continue;

			var bRad = (blips[i].AngleDeg - 90.0) * (Math.PI / 180.0);
			var bDist = radius * blips[i].RadiusNorm;
			var bx = cx + Math.Cos(bRad) * bDist;
			var by = cy + Math.Sin(bRad) * bDist;
			var blipPt = new Point(bx, by);

			var haloBrush = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp((int)(ping * 90f), 0, 255), beamR, beamG, beamB));
			var dotBrush = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp((int)(ping * 235f), 0, 255), coreR, coreG, coreB));
			context.DrawEllipse(haloBrush, null, blipPt, 5.2 * scale, 5.2 * scale);
			context.DrawEllipse(dotBrush, null, blipPt, 2.0 * scale, 2.0 * scale);

			if (ping > 0.72f)
			{
				var pulseT = (1f - ping) / 0.28f;
				var ringRadius = (3.0 + 9.0 * pulseT) * scale;
				var ringAlpha = (byte)Math.Clamp((int)((1f - pulseT) * 155f), 0, 255);
				var ringPen = new Pen(new SolidColorBrush(Color.FromArgb(ringAlpha, coreR, coreG, coreB)), 1.1 * scale);
				context.DrawEllipse(null, ringPen, blipPt, ringRadius, ringRadius);
			}
		}

		// 4. Draw crisp leading radar laser beam + soft outer glow along the leading edge.
		var leadRad = (sweepAngleDeg - 90.0) * (Math.PI / 180.0);
		var tip = new Point(cx + Math.Cos(leadRad) * (radius - 0.8 * scale), cy + Math.Sin(leadRad) * (radius - 0.8 * scale));

		var glowPen = new Pen(
			new SolidColorBrush(Color.FromArgb((byte)Math.Clamp((int)(78f * hoverBoost), 0, 255), beamR, beamG, beamB)),
			4.2 * scale,
			lineCap: PenLineCap.Round);
		var corePen = new Pen(
			new SolidColorBrush(Color.FromArgb(228, coreR, coreG, coreB)),
			1.55 * scale,
			lineCap: PenLineCap.Round);

		context.DrawLine(glowPen, center, tip);
		context.DrawLine(corePen, center, tip);

		// Subtle faction-tinted inner glass rim ring when hovering a game card.
		var factionRimAlpha = (byte)Math.Clamp((int)(MathF.Max(ra2Mix, yrMix) * 120f), 0, 255);
		if (factionRimAlpha > 3)
		{
			var rimPen = new Pen(new SolidColorBrush(Color.FromArgb(factionRimAlpha, beamR, beamG, beamB)), 1.35 * scale);
			context.DrawEllipse(null, rimPen, center, radius - 0.7 * scale, radius - 0.7 * scale);
		}

		// 5. Composite the 3D OpenRA2 Star + Silver Wrench & Sickle emblem ABOVE the radar sweep.
		if (EmblemBitmap != null)
		{
			var emblemRect = new Rect(
				offsetX + EmblemCropX * scale,
				offsetY + EmblemCropY * scale,
				EmblemCropSize * scale,
				EmblemCropSize * scale);
			context.DrawImage(EmblemBitmap, emblemRect);
		}
	}
}
