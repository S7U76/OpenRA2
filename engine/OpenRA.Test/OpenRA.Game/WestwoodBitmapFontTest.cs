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
using System.IO;
using NUnit.Framework;
using OpenRA.Graphics;
using OpenRA.Primitives;

namespace OpenRA.Test
{
	[TestFixture]
	public class WestwoodBitmapFontTest
	{
		static byte[] FontData()
		{
			var data = new byte[28 + 131072 + 2 * 17];
			using var writer = new BinaryWriter(new MemoryStream(data));
			writer.Write(new byte[] { (byte)'f', (byte)'o', (byte)'n', (byte)'T' });
			foreach (var field in new[] { 20, 1, 8, 17, 2, 17 })
				writer.Write(field);
			writer.BaseStream.Position = 28 + 'A' * 2;
			writer.Write((ushort)1);
			writer.BaseStream.Position = 28 + '\u062C' * 2;
			writer.Write((ushort)1);
			writer.BaseStream.Position = 28 + 'j' * 2;
			writer.Write((ushort)2);
			var a = 28 + 131072;
			data[a] = 3;
			data[a + 1 + 4] = 0x40;
			data[a + 1 + 5] = 0xA0;
			data[a + 1 + 6] = 0xE0;
			var j = a + 17;
			data[j] = 2;
			data[j + 1 + 3] = data[j + 1 + 4] = 0xC0;
			data[j + 1 + 6] = 0xC0;
			data[j + 1 + 15] = 0x80;
			return data;
		}

		[Test]
		public void RetainsNativePixelsAndUnicodeMapping()
		{
			using var font = new WestwoodBitmapFont(FontData());
			var a = font.CreateGlyph('A', 16, 1);
			Assert.That(a.Size, Is.EqualTo(new Size(3, 16)));
			Assert.That(a.Offset, Is.EqualTo(new int2(0, -16)));
			Assert.That(a.Advance, Is.EqualTo(4));
			Assert.That(a.Data[4 * 3 + 1], Is.EqualTo(255));
			Assert.That(a.Data[4 * 3], Is.Zero);
			Assert.That(font.CreateGlyph('\u062C', 16, 1).Data, Is.EqualTo(a.Data));
			var j = font.CreateGlyph('j', 16, 1);
			Assert.That(j.Data[2 * 2], Is.Zero);
			Assert.That(j.Data[3 * 2], Is.EqualTo(255));
			Assert.That(j.Data[4 * 2], Is.EqualTo(255));
			Assert.That(j.Data[15 * 2 + 1], Is.Zero);
		}

		[Test]
		public void ScalesByWholeSourcePixels()
		{
			using var font = new WestwoodBitmapFont(FontData());
			var a = font.CreateGlyph('A', 16, 2);
			Assert.That(a.Size, Is.EqualTo(new Size(6, 32)));
			Assert.That(a.Advance, Is.EqualTo(8));
			Assert.That(a.Data[8 * 6 + 2], Is.EqualTo(255));
			Assert.That(a.Data[9 * 6 + 3], Is.EqualTo(255));
			Assert.That(font.CreateGlyph('Z', 16, 1).Size.Width, Is.Zero);
		}

		[Test]
		public void RejectsTruncatedDataAndOversizedGlyphs()
		{
			var data = FontData();
			Array.Resize(ref data, data.Length - 1);
			Assert.Throws<InvalidDataException>(() => new WestwoodBitmapFont(data));
			data = FontData();
			data[28 + 131072] = 9;
			Assert.Throws<InvalidDataException>(() => new WestwoodBitmapFont(data));
		}
	}
}
