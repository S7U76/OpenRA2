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
using System.Linq;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public readonly struct RA2ScoreGraphSeries
	{
		public readonly string Name;
		public readonly Color Color;
		public readonly IReadOnlyList<int> Samples;

		public RA2ScoreGraphSeries(string name, Color color, IReadOnlyList<int> samples)
		{
			Name = name;
			Color = color;
			Samples = samples ?? Array.Empty<int>();
		}
	}

	public class RA2ScoreGraphWidget : Widget
	{
		public string Title = string.Empty;
		public string TitleFont = "RA2Skirmish";
		public string AxisFont = "Tiny";
		public Color FillColor = Color.FromArgb(212, 10, 2, 4);
		public Color BorderColor = Color.FromArgb(255, 139, 30, 36);
		public Color GridColor = Color.FromArgb(110, 139, 30, 36);
		public Color AxisColor = Color.FromArgb(220, 180, 60, 64);
		public Color TitleColor = Color.FromArgb(255, 255, 255, 0);
		public Color LabelColor = Color.FromArgb(255, 210, 200, 180);

		public Func<IReadOnlyList<RA2ScoreGraphSeries>> GetSeries = () => Array.Empty<RA2ScoreGraphSeries>();

		public RA2ScoreGraphWidget()
		{
			IgnoreMouseOver = true;
		}

		protected RA2ScoreGraphWidget(RA2ScoreGraphWidget other)
			: base(other)
		{
			Title = other.Title;
			TitleFont = other.TitleFont;
			AxisFont = other.AxisFont;
			FillColor = other.FillColor;
			BorderColor = other.BorderColor;
			GridColor = other.GridColor;
			AxisColor = other.AxisColor;
			TitleColor = other.TitleColor;
			LabelColor = other.LabelColor;
			GetSeries = other.GetSeries;
		}

		public override Widget Clone()
		{
			return new RA2ScoreGraphWidget(this);
		}

		public override void Draw()
		{
			var cr = Game.Renderer.RgbaColorRenderer;
			var rb = RenderBounds;
			var tl = new float2(rb.Left, rb.Top);
			var br = new float2(rb.Right, rb.Bottom);

			cr.FillRect(tl, br, FillColor);
			cr.DrawRect(tl, br, 1, BorderColor);

			if (!Game.Renderer.Fonts.TryGetValue(TitleFont, out var titleFont))
				titleFont = Game.Renderer.Fonts.Values.First();

			if (!Game.Renderer.Fonts.TryGetValue(AxisFont, out var axisFont))
				axisFont = titleFont;

			if (!string.IsNullOrEmpty(Title))
				titleFont.DrawText(Title, new float2(rb.Left + 10, rb.Top + 6), TitleColor);

			var series = GetSeries?.Invoke() ?? Array.Empty<RA2ScoreGraphSeries>();

			const int LeftMargin = 52;
			const int RightMargin = 14;
			const int TopMargin = 28;
			const int BottomMargin = 22;

			var plotLeft = rb.Left + LeftMargin;
			var plotRight = rb.Right - RightMargin;
			var plotTop = rb.Top + TopMargin;
			var plotBottom = rb.Bottom - BottomMargin;
			var plotW = Math.Max(1, plotRight - plotLeft);
			var plotH = Math.Max(1, plotBottom - plotTop);

			var rawMax = 0;
			var maxSamples = 0;
			foreach (var s in series)
			{
				if (s.Samples.Count > maxSamples)
					maxSamples = s.Samples.Count;

				for (var i = 0; i < s.Samples.Count; i++)
					if (s.Samples[i] > rawMax)
						rawMax = s.Samples[i];
			}

			var yMax = ComputeNiceCeiling(rawMax);
			const int HorizontalLines = 4;

			for (var i = 0; i <= HorizontalLines; i++)
			{
				var frac = (float)i / HorizontalLines;
				var y = plotBottom - (frac * plotH);
				var lineColor = i == 0 ? AxisColor : GridColor;
				cr.DrawLine(new float2(plotLeft, y), new float2(plotRight, y), 1, lineColor);

				var tickValue = (int)Math.Round(yMax * frac);
				var label = FormatCurrencyTick(tickValue);
				var size = axisFont.Measure(label);
				axisFont.DrawText(label, new float2(plotLeft - size.X - 6, y - (size.Y / 2f)), LabelColor);
			}

			// Vertical axis and X time ticks (each sample = 30s)
			cr.DrawLine(new float2(plotLeft, plotTop), new float2(plotLeft, plotBottom), 1, AxisColor);

			var totalIntervals = Math.Max(1, maxSamples - 1);
			var totalMinutes = totalIntervals * 0.5f;
			var xTicks = Math.Min(6, Math.Max(2, totalIntervals));
			for (var i = 0; i <= xTicks; i++)
			{
				var frac = (float)i / xTicks;
				var x = plotLeft + (frac * plotW);
				if (i > 0)
					cr.DrawLine(new float2(x, plotTop), new float2(x, plotBottom), 1, GridColor);

				var mins = totalMinutes * frac;
				var xText = mins < 1f && mins > 0f
					? $"{(int)Math.Round(mins * 60)}s"
					: $"{(int)Math.Round(mins)}m";
				var size = axisFont.Measure(xText);
				axisFont.DrawText(xText, new float2(x - (size.X / 2f), plotBottom + 4), LabelColor);
			}

			if (series.Count == 0 || maxSamples == 0)
			{
				var emptyText = "No graph data";
				var size = axisFont.Measure(emptyText);
				axisFont.DrawText(emptyText, new float2(plotLeft + ((plotW - size.X) / 2f), plotTop + ((plotH - size.Y) / 2f)), LabelColor);
				return;
			}

			foreach (var s in series)
			{
				if (s.Samples.Count == 0)
					continue;

				if (s.Samples.Count == 1)
				{
					var y = plotBottom - (Math.Clamp(s.Samples[0] / (float)yMax, 0f, 1f) * plotH);
					cr.DrawLine(new float2(plotLeft, y), new float2(plotRight, y), 2f, s.Color);
					continue;
				}

				var points = new float3[s.Samples.Count];
				var denom = Math.Max(1, maxSamples - 1);
				for (var i = 0; i < s.Samples.Count; i++)
				{
					var x = plotLeft + ((i / (float)denom) * plotW);
					var clamped = Math.Clamp(s.Samples[i] / (float)yMax, 0f, 1f);
					var y = plotBottom - (clamped * plotH);
					points[i] = new float3(x, y, 0);
				}

				cr.DrawLine(points, 2f, s.Color);
			}
		}

		static int ComputeNiceCeiling(int rawMax)
		{
			if (rawMax <= 1000)
				return 1000;

			var step = rawMax <= 5000 ? 1000
				: rawMax <= 20000 ? 2500
				: rawMax <= 50000 ? 5000
				: 10000;

			return ((rawMax + step - 1) / step) * step;
		}

		static string FormatCurrencyTick(int value)
		{
			if (value >= 1000)
			{
				var k = value / 1000f;
				return value % 1000 == 0
					? $"${(int)k}k"
					: $"${k.ToString("0.0", CultureInfo.InvariantCulture)}k";
			}

			return "$" + value.ToString(CultureInfo.InvariantCulture);
		}
	}
}
