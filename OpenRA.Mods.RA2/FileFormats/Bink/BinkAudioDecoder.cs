#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 *
 * Bink Audio (RDFT) decoder derived from FFmpeg (libavcodec/binkaudio.c),
 * Copyright (c) 2007-2011 Peter Ross, Copyright (c) 2009 Daniel Verkamp,
 * licensed under LGPL 2.1+ and relicensed under GPLv3 per LGPL 2.1 Section 3.
 */
#endregion

using System;
using System.IO;

namespace OpenRA.Mods.RA2.FileFormats.Bink
{
	public sealed class BinkAudioDecoder
	{
		readonly int frameLen;
		readonly int overlapLen;
		readonly int blockSize;
		readonly int numBands;
		readonly float root;
		readonly int[] bands = new int[26];
		readonly float[] quantTable = new float[96];
		readonly float[] previous;
		readonly float[] coeffs;
		readonly float[] fftRe;
		readonly float[] fftIm;
		readonly float[] outBlock;
		readonly float[] twiddleCos;
		readonly float[] twiddleSin;
		readonly int[] bitRev;
		bool first = true;

		public int SampleRate { get; }
		public int Channels { get; }

		public BinkAudioDecoder(int sampleRate, int channels)
		{
			SampleRate = sampleRate;
			Channels = channels;

			int frameLenBits;
			if (sampleRate < 22050)
				frameLenBits = 9;
			else if (sampleRate < 44100)
				frameLenBits = 10;
			else
				frameLenBits = 11;

			// Bink Audio RDFT interleaves channels in a single transform of size frameLen * channels
			var effectiveSampleRate = sampleRate * channels;
			if (channels == 2)
				frameLenBits += 1;

			frameLen = 1 << frameLenBits;
			overlapLen = frameLen / 16;
			blockSize = frameLen - overlapLen;

			var sampleRateHalf = (effectiveSampleRate + 1) / 2;
			root = 2.0f / (MathF.Sqrt(frameLen) * 32768.0f);
			for (var i = 0; i < 96; i++)
				quantTable[i] = MathF.Exp(i * 0.15289164787221953823f) * root;

			for (numBands = 1; numBands < 25; numBands++)
				if (sampleRateHalf <= BinkData.WmaCriticalFreqs[numBands - 1])
					break;

			bands[0] = 2;
			for (var i = 1; i < numBands; i++)
				bands[i] = (int)((long)BinkData.WmaCriticalFreqs[i - 1] * frameLen / sampleRateHalf) & ~1;
			bands[numBands] = frameLen;

			previous = new float[overlapLen];
			coeffs = new float[frameLen + 2];
			fftRe = new float[frameLen];
			fftIm = new float[frameLen];
			outBlock = new float[frameLen];

			// Precompute bit-reversal and twiddle factors for radix-2 inverse FFT of length frameLen
			bitRev = new int[frameLen];
			for (var i = 0; i < frameLen; i++)
			{
				var r = 0;
				var x = i;
				for (var b = 0; b < frameLenBits; b++)
				{
					r = (r << 1) | (x & 1);
					x >>= 1;
				}

				bitRev[i] = r;
			}

			var half = frameLen / 2;
			twiddleCos = new float[half];
			twiddleSin = new float[half];
			for (var k = 0; k < half; k++)
			{
				var angle = 2.0 * Math.PI * k / frameLen;
				twiddleCos[k] = (float)Math.Cos(angle);
				twiddleSin[k] = (float)Math.Sin(angle);
			}
		}

		public void Reset()
		{
			first = true;
			Array.Clear(previous, 0, previous.Length);
		}

		public void DecodePacket(byte[] packet, int offset, int length, MemoryStream pcmOut)
		{
			if (length < 4)
				return;

			var gb = new BinkBitReader(packet, offset, length);

			// First 32 bits report decompressed byte size (skip per binkaudio.c)
			gb.SkipBits(32);

			while (gb.BitsLeft >= 58)
			{
				if (!DecodeBlock(gb))
					break;

				// Write blockSize samples as 16-bit signed LE PCM
				for (var i = 0; i < blockSize; i++)
				{
					var sample = outBlock[i] * 32768.0f;
					int s;
					if (sample >= 32767.0f)
						s = 32767;
					else if (sample <= -32768.0f)
						s = -32768;
					else
						s = (int)MathF.Round(sample);

					pcmOut.WriteByte((byte)(s & 0xFF));
					pcmOut.WriteByte((byte)((s >> 8) & 0xFF));
				}

				gb.Align32();
			}
		}

		static float ReadBinkFloat(BinkBitReader gb)
		{
			var power = (int)gb.ReadBits(5);
			var mantissa = (float)gb.ReadBits(23);
			var f = mantissa * MathF.Pow(2.0f, power - 23);
			if (gb.ReadBit() != 0)
				f = -f;
			return f;
		}

		bool DecodeBlock(BinkBitReader gb)
		{
			if (gb.BitsLeft < 58)
				return false;

			coeffs[0] = ReadBinkFloat(gb) * root;
			coeffs[1] = ReadBinkFloat(gb) * root;

			if (gb.BitsLeft < numBands * 8)
				return false;

			var quant = new float[25];
			for (var i = 0; i < numBands; i++)
			{
				var val = (int)gb.ReadBits(8);
				quant[i] = quantTable[Math.Min(val, 95)];
			}

			var k = 0;
			var q = quant[0];
			var idx = 2;
			while (idx < frameLen)
			{
				int j;
				if (gb.ReadBit() != 0)
				{
					var v = (int)gb.ReadBits(4);
					j = idx + BinkData.AudioRleLens[v] * 8;
				}
				else
					j = idx + 8;

				if (j > frameLen)
					j = frameLen;

				var width = (int)gb.ReadBits(4);
				if (width == 0)
				{
					Array.Clear(coeffs, idx, j - idx);
					idx = j;
					while (bands[k] < idx)
						q = quant[k++];
				}
				else
				{
					while (idx < j)
					{
						if (bands[k] == idx)
							q = quant[k++];
						var coeff = (int)gb.ReadBits(width);
						if (coeff != 0)
							coeffs[idx] = gb.ReadBit() != 0 ? -q * coeff : q * coeff;
						else
							coeffs[idx] = 0.0f;
						idx++;
					}
				}
			}

			// Prepare half-spectrum for inverse RDFT (exact binkaudio.c lines 273-278)
			for (var i = 2; i < frameLen; i += 2)
				coeffs[i + 1] = -coeffs[i + 1];

			coeffs[frameLen] = coeffs[1];
			coeffs[frameLen + 1] = 0.0f;
			coeffs[1] = 0.0f;

			InverseRdft();

			// Overlap-add smoothing window with previous block
			if (!first)
			{
				var count = overlapLen;
				for (var i = 0; i < overlapLen; i++)
					outBlock[i] = (previous[i] * (count - i) + outBlock[i] * i) / count;
			}

			Array.Copy(outBlock, frameLen - overlapLen, previous, 0, overlapLen);
			first = false;
			return true;
		}

		void InverseRdft()
		{
			var n = frameLen;
			var half = n >> 1;

			// Build full Hermitian-symmetric spectrum in bit-reversed order:
			// X[0] = (coeffs[0], 0), X[half] = (coeffs[n], 0)
			// X[k] = (coeffs[2k], coeffs[2k+1]), X[n - k] = conj(X[k])
			fftRe[bitRev[0]] = coeffs[0];
			fftIm[bitRev[0]] = 0.0f;
			fftRe[bitRev[half]] = coeffs[n];
			fftIm[bitRev[half]] = 0.0f;

			for (var k = 1; k < half; k++)
			{
				var re = coeffs[2 * k];
				var im = coeffs[2 * k + 1];
				var rk = bitRev[k];
				var rnk = bitRev[n - k];
				fftRe[rk] = re;
				fftIm[rk] = im;
				fftRe[rnk] = re;
				fftIm[rnk] = -im;
			}

			// Iterative radix-2 inverse FFT (+2*pi*k/m)
			for (var len = 2; len <= n; len <<= 1)
			{
				var halfLen = len >> 1;
				var step = n / len;
				for (var i = 0; i < n; i += len)
				{
					var tw = 0;
					for (var j = 0; j < halfLen; j++)
					{
						var uIdx = i + j;
						var vIdx = uIdx + halfLen;
						var wRe = twiddleCos[tw];
						var wIm = twiddleSin[tw];
						tw += step;

						var vRe = fftRe[vIdx];
						var vIm = fftIm[vIdx];
						var tRe = wRe * vRe - wIm * vIm;
						var tIm = wRe * vIm + wIm * vRe;

						var uRe = fftRe[uIdx];
						var uIm = fftIm[uIdx];
						fftRe[uIdx] = uRe + tRe;
						fftIm[uIdx] = uIm + tIm;
						fftRe[vIdx] = uRe - tRe;
						fftIm[vIdx] = uIm - tIm;
					}
				}
			}

			// FFmpeg AV_TX_FLOAT_RDFT inverse uses scale = 0.5f
			for (var i = 0; i < n; i++)
				outBlock[i] = fftRe[i] * 0.5f;
		}
	}
}
