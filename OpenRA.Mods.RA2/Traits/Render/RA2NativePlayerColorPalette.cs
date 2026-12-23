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
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public class RA2NativePlayerColorPaletteInfo : PlayerColorPaletteInfo
	{
		public readonly bool Enabled = false;
		public override object Create(ActorInitializer init) => new RA2NativePlayerColorPalette(this);
	}

	public sealed class RA2NativePlayerColorPalette : ILoadsPlayerPalettes
	{
		readonly RA2NativePlayerColorPaletteInfo info;
		public RA2NativePlayerColorPalette(RA2NativePlayerColorPaletteInfo info) { this.info = info; }
		public void LoadPlayerPalettes(WorldRenderer wr, string playerName, Color color, bool replaceExisting)
		{
			var indices = info.RemapIndex.Length == 0 ? Enumerable.Range(0, 256).ToArray() : info.RemapIndex;
			var palette = new ImmutablePalette(wr.Palette(info.BasePalette).Palette,
				new RA2NativePresetRemap(indices, color, info.Enabled));
			wr.AddPalette(info.BaseName + playerName, palette, info.AllowModifiers, replaceExisting);
		}
	}

	public sealed class RA2NativePresetRemap : IPaletteRemap
	{
		// RA2 1.006 output, before light conversion; native-remap.csv reproduces all 128 entries.
		static readonly Dictionary<int, string> Ramps = new()
		{
			{ 0xDDE504, "E1DB3FD1CC35C8C32DBEB826B3AE20A7A21A9994158B87117C780D6B670A5B5807494605373503252302121101000000" },
			{ 0xFF151B, "FA4D4DE74242DE3939D33131C72A2AB92424AA1E1E9A1818891414770F0F650C0C5109093D0606290404140202000000" },
			{ 0x2875EB, "4A80CF4073C0396CB83264AF2C5DA526559A214C8D1C4480173B721333630F2A530B2143081933051122020811000000" },
			{ 0x3AD329, "5ECD5253BE484CB74145AE3A3EA33338982D318C282B7F2225711D1F62181A531314430F0E320B092107051103000000" },
			{ 0xFEA317, "FAB34DE7A342DE9A39D39031C7872AB97C24AA701E9A6418895914774C0F65400C5133093D2606291904140C02000000" },
			{ 0x31D7E7, "8FFAE580E7D378DEC96ED3BF66C7B45CB9A653AA98499A8A40897A37776A2D655A2451481B3D36122924081411000000" },
			{ 0x9228BC, "9B4AB98E40AB8739A47F349C772E936F288965237E5B1E725019654615583A114A2F0D3C23092D17061E0B030F000000" },
			{ 0xFF99ED, "FAADEBE79DD8DE95D0D38BC4C782B9B976ABAA6C9E9A608E89557E77496E653D5D51314A3D2438291825140C12000000" },
		};
		readonly PlayerColorRemap fallback;
		readonly int[] indices;
		readonly byte[] ramp;
		public RA2NativePresetRemap(int[] indices, Color color, bool enabled)
		{
			this.indices = indices;
			fallback = new PlayerColorRemap(indices, color);
			var key = color.R << 16 | color.G << 8 | color.B;
			if (enabled && Ramps.TryGetValue(key, out var hex))
				ramp = Convert.FromHexString(hex);
		}
		public Color GetRemappedColor(Color original, int index)
		{
			if (ramp == null)
				return fallback.GetRemappedColor(original, index);
			if (index < 16 || index > 31 || Array.IndexOf(indices, index) < 0)
				return original;
			var offset = (index - 16) * 3;
			return Color.FromArgb(original.A, ramp[offset], ramp[offset + 1], ramp[offset + 2]);
		}
	}
}
