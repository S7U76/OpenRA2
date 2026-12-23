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
using System.Linq;
using OpenRA.Primitives;

namespace OpenRA.Graphics
{
	public class PlayerColorRemap : IPaletteRemap
	{
		readonly int[] remapIndices;
		readonly float hue;
		readonly float saturation;
		readonly float value;
		readonly bool useLinearColorSpace;

		public PlayerColorRemap(int[] remapIndices, Color color, bool useLinearColorSpace = false)
		{
			this.remapIndices = remapIndices;
			this.useLinearColorSpace = useLinearColorSpace;

			if (useLinearColorSpace)
			{
				var (r, g, b) = color.ToLinear();
				(hue, saturation, value) = Color.RgbToHsv(r, g, b);
			}
			else
			{
				(hue, saturation, value) = Color.RgbToHsv(color.R, color.G, color.B);
			}
		}

		public Color GetRemappedColor(Color original, int index)
		{
			if (!remapIndices.Contains(index))
				return original;

			if (useLinearColorSpace)
			{
				// Color remapping is applied in a linear color space, so start
				// by undoing the pre-multiplied alpha and gamma corrections
				var (r, g, b) = original.ToLinear();

				// Calculate the brightness (i.e HSV value) of the original colour
				// This inlines the single line of Color.RgbToHsv() that we need
				var value = Math.Max(Math.Max(r, g), b);

				// Construct the new RGB color
				(r, g, b) = Color.HsvToRgb(hue, saturation, value * this.value);

				// Convert linear back to SRGB and pre-multiply by the alpha
				return Color.FromLinear(original.A, r, g, b);
			}
			else
			{
				// Authentic Westwood RA2 color remapping in perceptual sRGB display space
				var origR = original.R / 255f;
				var origG = original.G / 255f;
				var origB = original.B / 255f;
				var val = Math.Max(origR, Math.Max(origG, origB));

				var (r, g, b) = Color.HsvToRgb(hue, saturation, val * value);

				return Color.FromArgb(
					original.A,
					(byte)Math.Clamp((int)Math.Round(r * 255f), 0, 255),
					(byte)Math.Clamp((int)Math.Round(g * 255f), 0, 255),
					(byte)Math.Clamp((int)Math.Round(b * 255f), 0, 255));
			}
		}
	}
}
