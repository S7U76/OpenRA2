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

using System.Buffers.Binary;
using OpenRA.FileFormats;
using OpenRA.Graphics;
using OpenRA.Mods.Cnc.FileSystem;

static partial class RetailUi
{
    sealed class Canvas
    {
        public readonly int Width;
        public readonly int Height;
        public readonly byte[] Data;

        public Canvas(int width, int height)
        {
            Width = width;
            Height = height;
            Data = new byte[width * height * 4];
        }

        public void FillRect(int x, int y, int w, int h, byte r, byte g, byte b, byte a)
        {
            var x0 = Math.Max(0, x);
            var y0 = Math.Max(0, y);
            var x1 = Math.Min(Width, x + w);
            var y1 = Math.Min(Height, y + h);
            for (var row = y0; row < y1; ++row)
            {
                var off = (row * Width + x0) * 4;
                for (var col = x0; col < x1; ++col, off += 4)
                {
                    Data[off] = r;
                    Data[off + 1] = g;
                    Data[off + 2] = b;
                    Data[off + 3] = a;
                }
            }
        }

        public void DrawRectOutline(int x, int y, int w, int h, byte r, byte g, byte b, byte a)
        {
            FillRect(x, y, w, 1, r, g, b, a);
            FillRect(x, y + h - 1, w, 1, r, g, b, a);
            FillRect(x, y, 1, h, r, g, b, a);
            FillRect(x + w - 1, y, 1, h, r, g, b, a);
        }

        public void SetPixel(int x, int y, byte r, byte g, byte b, byte a)
        {
            if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
                return;
            var off = (y * Width + x) * 4;
            Data[off] = r;
            Data[off + 1] = g;
            Data[off + 2] = b;
            Data[off + 3] = a;
        }

        public void Blit(Canvas src, int dstX, int dstY, int srcX = 0, int srcY = 0, int w = -1, int h = -1, bool alphaBlend = false)
        {
            if (w < 0) w = src.Width - srcX;
            if (h < 0) h = src.Height - srcY;
            for (var row = 0; row < h; ++row)
            {
                var dy = dstY + row;
                var sy = srcY + row;
                if ((uint)dy >= (uint)Height || (uint)sy >= (uint)src.Height)
                    continue;
                for (var col = 0; col < w; ++col)
                {
                    var dx = dstX + col;
                    var sx = srcX + col;
                    if ((uint)dx >= (uint)Width || (uint)sx >= (uint)src.Width)
                        continue;
                    var s = (sy * src.Width + sx) * 4;
                    var d = (dy * Width + dx) * 4;
                    var sa = src.Data[s + 3];
                    if (alphaBlend)
                    {
                        if (sa == 0) continue;
                        if (sa == 255)
                        {
                            Data[d] = src.Data[s];
                            Data[d + 1] = src.Data[s + 1];
                            Data[d + 2] = src.Data[s + 2];
                            Data[d + 3] = 255;
                        }
                        else
                        {
                            var inv = 255 - sa;
                            Data[d] = (byte)((src.Data[s] * sa + Data[d] * inv) / 255);
                            Data[d + 1] = (byte)((src.Data[s + 1] * sa + Data[d + 1] * inv) / 255);
                            Data[d + 2] = (byte)((src.Data[s + 2] * sa + Data[d + 2] * inv) / 255);
                            Data[d + 3] = (byte)Math.Min(255, sa + Data[d + 3] * inv / 255);
                        }
                    }
                    else
                    {
                        Data[d] = src.Data[s];
                        Data[d + 1] = src.Data[s + 1];
                        Data[d + 2] = src.Data[s + 2];
                        Data[d + 3] = sa;
                    }
                }
            }
        }

        public Canvas CloneDimmed(float factor)
        {
            var copy = new Canvas(Width, Height);
            for (var i = 0; i < Data.Length; i += 4)
            {
                copy.Data[i] = (byte)Math.Clamp((int)(Data[i] * factor), 0, 255);
                copy.Data[i + 1] = (byte)Math.Clamp((int)(Data[i + 1] * factor), 0, 255);
                copy.Data[i + 2] = (byte)Math.Clamp((int)(Data[i + 2] * factor), 0, 255);
                copy.Data[i + 3] = Data[i + 3];
            }
            return copy;
        }

        public Canvas CloneRgb565()
        {
            var copy = new Canvas(Width, Height);
            for (var i = 0; i < Data.Length; i += 4)
            {
                var r = Data[i] >> 3;
                var g = Data[i + 1] >> 2;
                var b = Data[i + 2] >> 3;
                copy.Data[i] = (byte)((r << 3) | (r >> 2));
                copy.Data[i + 1] = (byte)((g << 2) | (g >> 4));
                copy.Data[i + 2] = (byte)((b << 3) | (b >> 2));
                copy.Data[i + 3] = Data[i + 3];
            }
            return copy;
        }

        public void SavePng(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new Png(Data, SpriteFrameType.Rgba32, Width, Height).Save());
        }
    }

    static void DrawGameFontCentered(Canvas canvas, byte[] font, string text, int centerX, int topY, byte r, byte g, byte b)
    {
        var pitch = (int)BinaryPrimitives.ReadUInt32LittleEndian(font.AsSpan(8, 4));
        var stride = (int)BinaryPrimitives.ReadUInt32LittleEndian(font.AsSpan(24, 4));
        var height = (stride - 1) / pitch;
        const int glyphTableStart = 28 + 65536 * 2;

        // Match OpenRA's WestwoodBitmapFont: each glyph advances by (nativeWidth + 1) pixels.
        var totalWidth = 0;
        var glyphs = new int[text.Length];
        for (var i = 0; i < text.Length; ++i)
        {
            var code = text[i];
            var idx = BinaryPrimitives.ReadUInt16LittleEndian(font.AsSpan(28 + code * 2, 2));
            glyphs[i] = idx > 0 ? glyphTableStart + (idx - 1) * stride : -1;
            if (glyphs[i] >= 0 && glyphs[i] < font.Length)
                totalWidth += font[glyphs[i]] + (i + 1 < text.Length ? 1 : 0);
        }

        var x = centerX - totalWidth / 2;
        var rows = Math.Min(16, height);
        foreach (var gOff in glyphs)
        {
            if (gOff < 0 || gOff + stride > font.Length)
                continue;
            var gw = font[gOff];
            for (var row = 0; row < rows; ++row)
                for (var col = 0; col < gw; ++col)
                    if ((font[gOff + 1 + row * pitch + (col >> 3)] & (0x80 >> (col & 7))) != 0)
                        canvas.SetPixel(x + col, topY + row, r, g, b, 255);
            x += gw + 1;
        }
    }

    static Canvas DecodeShp(byte[] data, byte[] pal, int frameIndex, bool transparentZero, bool shiftOnly = false)
    {
        var width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2, 2));
        var height = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4, 2));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6, 2));
        if (frameIndex >= count)
            throw new InvalidDataException($"SHP frame {frameIndex} out of range ({count}).");

        var hdr = 8 + frameIndex * 24;
        var fx = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(hdr, 2));
        var fy = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(hdr + 2, 2));
        var fw = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(hdr + 4, 2));
        var fh = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(hdr + 6, 2));
        var fmt = data[hdr + 8];
        var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(hdr + 20, 4));

        var canvas = new Canvas(width, height);
        if (fw == 0 || fh == 0 || offset == 0)
            return canvas;

        var pixels = new byte[fw * fh];
        var pos = offset;
        for (var row = 0; row < fh; ++row)
        {
            var rowDst = row * fw;
            if (fmt == 3)
            {
                var lineLen = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos, 2));
                var end = pos + lineLen;
                pos += 2;
                var col = 0;
                while (pos < end && col < fw)
                {
                    var val = data[pos++];
                    if (val == 0)
                    {
                        var run = data[pos++];
                        col += run;
                    }
                    else
                    {
                        pixels[rowDst + col++] = val;
                    }
                }
                pos = end;
            }
            else if (fmt == 2)
            {
                var lineLen = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos, 2));
                Buffer.BlockCopy(data, pos + 2, pixels, rowDst, Math.Min(fw, lineLen - 2));
                pos += lineLen;
            }
            else
            {
                Buffer.BlockCopy(data, pos, pixels, rowDst, fw);
                pos += fw;
            }
        }

        for (var row = 0; row < fh; ++row)
            for (var col = 0; col < fw; ++col)
            {
                var idx = pixels[row * fw + col];
                if (transparentZero && idx == 0)
                    continue;
                var r = shiftOnly ? (byte)(pal[idx * 3] << 2) : (byte)((pal[idx * 3] << 2) | (pal[idx * 3] >> 4));
                var g = shiftOnly ? (byte)(pal[idx * 3 + 1] << 2) : (byte)((pal[idx * 3 + 1] << 2) | (pal[idx * 3 + 1] >> 4));
                var b = shiftOnly ? (byte)(pal[idx * 3 + 2] << 2) : (byte)((pal[idx * 3 + 2] << 2) | (pal[idx * 3 + 2] >> 4));
                canvas.SetPixel(fx + col, fy + row, r, g, b, 255);
            }

        return canvas;
    }

    static Canvas DecodePcx(byte[] data, bool maskMagenta = false)
    {
        if (data.Length < 128 || data[0] != 10)
            throw new InvalidDataException("Invalid PCX header.");

        var bpp = data[3];
        var x0 = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4, 2));
        var y0 = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6, 2));
        var x1 = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8, 2));
        var y1 = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(10, 2));
        var planes = data[65];
        var bytesPerLine = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(66, 2));
        var width = x1 - x0 + 1;
        var height = y1 - y0 + 1;

        var scanlineLen = planes * bytesPerLine;
        var decoded = new byte[height * scanlineLen];
        var src = 128;
        var dst = 0;
        while (dst < decoded.Length && src < data.Length)
        {
            var b = data[src++];
            if ((b & 0xC0) == 0xC0)
            {
                var count = b & 0x3F;
                var val = data[src++];
                var take = Math.Min(count, decoded.Length - dst);
                Array.Fill(decoded, val, dst, take);
                dst += take;
            }
            else
            {
                decoded[dst++] = b;
            }
        }

        var canvas = new Canvas(width, height);
        if (bpp == 8 && planes == 1)
        {
            if (data.Length < 769 || data[^769] != 12)
                throw new InvalidDataException("Missing 256-color PCX palette.");
            var palStart = data.Length - 768;
            for (var y = 0; y < height; ++y)
                for (var x = 0; x < width; ++x)
                {
                    var idx = decoded[y * bytesPerLine + x];
                    var r = data[palStart + idx * 3];
                    var g = data[palStart + idx * 3 + 1];
                    var b = data[palStart + idx * 3 + 2];
                    // Westwood PCX files use hot magenta (255, 0, 255) as the transparent colorkey.
                    if (maskMagenta && r == 255 && g == 0 && b == 255)
                        continue;
                    canvas.SetPixel(x, y, r, g, b, 255);
                }
        }
        else if (bpp == 8 && planes == 3)
        {
            for (var y = 0; y < height; ++y)
            {
                var rowOff = y * scanlineLen;
                for (var x = 0; x < width; ++x)
                    canvas.SetPixel(x, y, decoded[rowOff + x], decoded[rowOff + bytesPerLine + x], decoded[rowOff + 2 * bytesPerLine + x], 255);
            }
        }
        else
            throw new NotSupportedException($"Unsupported PCX format: bpp={bpp}, planes={planes}.");

        return canvas;
    }

    static MixLoader.MixFile OpenMix(string dir, string name, string[] members) =>
        new(AssetPathHelper.OpenReadCaseInsensitive(dir, name), name, members);

    static MixLoader.MixFile OpenChild(MixLoader.MixFile parent, string name, string[] members) =>
        new(parent.GetStream(name) ?? throw new FileNotFoundException($"{parent.Name} is missing {name}."), name, members);

    static byte[] ReadBytes(MixLoader.MixFile mix, string name)
    {
        using var stream = mix.GetStream(name) ?? throw new FileNotFoundException($"{mix.Name} is missing {name}.");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }
}
