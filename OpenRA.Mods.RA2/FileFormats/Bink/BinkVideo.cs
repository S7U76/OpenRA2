#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 *
 * Bink 1 container demuxer and video decoder derived from FFmpeg
 * (libavformat/bink.c, libavcodec/bink.c),
 * Copyright (c) 2008-2011 Peter Ross, Daniel Verkamp, Konstantin Shishkov,
 * licensed under LGPL 2.1+ and relicensed under GPLv3 per LGPL 2.1 Section 3.
 */
#endregion

using System;
using System.IO;
using System.Numerics;
using OpenRA.Video;

namespace OpenRA.Mods.RA2.FileFormats.Bink
{
	public sealed class BinkVideo : IVideo
	{
		const int SrcBlockTypes = 0;
		const int SrcSubBlockTypes = 1;
		const int SrcColors = 2;
		const int SrcPattern = 3;
		const int SrcXOff = 4;
		const int SrcYOff = 5;
		const int SrcIntraDc = 6;
		const int SrcInterDc = 7;
		const int SrcRun = 8;
		const int NbSrc = 9;

		const int SkipBlock = 0;
		const int ScaledBlock = 1;
		const int MotionBlock = 2;
		const int RunBlock = 3;
		const int ResidueBlock = 4;
		const int IntraBlock = 5;
		const int FillBlock = 6;
		const int InterBlock = 7;
		const int PatternBlock = 8;
		const int RawBlock = 9;

		const int DcStartBits = 11;
		const uint BinkFlagAlpha = 0x00100000;
		const ushort BinkAudStereo = 0x2000;
		const ushort BinkAudUseDct = 0x1000;

		sealed class HuffmanTree
		{
			public int VlcNum;
			public readonly byte[] Syms = new byte[16];
		}

		sealed class Bundle
		{
			public int Len;
			public readonly HuffmanTree Tree = new();
			public byte[] Bytes;
			public short[] Shorts;
			public int CurDec;
			public int CurPtr;
		}

		public ushort FrameCount { get; }
		public byte Framerate { get; }
		public ushort Width { get; }
		public ushort Height { get; }

		public byte[] CurrentFrameData { get; }
		public int CurrentFrameIndex { get; private set; }

		public bool HasAudio { get; }
		public byte[] AudioData { get; }
		public int AudioChannels { get; }
		public int SampleBits { get; }
		public int SampleRate { get; }

		readonly Stream stream;
		readonly long streamStart;
		readonly char version;
		readonly bool hasAlpha;
		readonly bool swapPlanes;
		readonly uint numAudioTracks;
		readonly uint[] frameOffsets;
		readonly uint[] frameSizes;
		readonly int paddedWidth;

		// Y, U, V plane buffers (current + previous)
		readonly int strideY, strideUV;
		readonly byte[][] currPlanes = new byte[3][];
		readonly byte[][] prevPlanes = new byte[3][];
		bool hasPrevFrame;

		// Decoder scratch buffers (zero per-frame heap allocations)
		readonly Bundle[] bundles = new Bundle[NbSrc];
		readonly HuffmanTree[] colHigh = new HuffmanTree[16];
		int colLastVal;
		readonly byte[] packetBuf;
		readonly byte[] ublock = new byte[64];
		readonly short[] resBlock = new short[64];
		readonly int[] dctBlock = new int[64];
		readonly int[] idctTemp = new int[64];
		readonly int[] coefIdx = new int[64];
		readonly int[] coefList = new int[128];
		readonly int[] modeList = new int[128];
		readonly int[] nzCoeff = new int[64];
		readonly int[] coordMap = new int[64];
		readonly byte[] tmpTree1 = new byte[16];
		readonly byte[] tmpTree2 = new byte[16];

		public BinkVideo(Stream stream, bool useFramePadding)
		{
			this.stream = stream;
			streamStart = stream.Position;

			var sig = stream.ReadASCII(4);
			if (sig.Length != 4 || !sig.StartsWith("BIK", StringComparison.Ordinal))
				throw new InvalidDataException($"Invalid Bink signature '{sig}'.");

			version = sig[3];
			if (version != 'i' && version != 'h' && version != 'g' && version != 'f' && version != 'k')
				throw new NotSupportedException($"Unsupported Bink version '{sig}'.");

			var fileSize = stream.ReadUInt32() + 8;
			var totalFrames = stream.ReadUInt32();
			var maxFrameSize = stream.ReadUInt32();
			stream.ReadUInt32(); // unused
			var width = stream.ReadUInt32();
			var height = stream.ReadUInt32();
			var fpsNum = stream.ReadUInt32();
			var fpsDen = stream.ReadUInt32();
			var videoFlags = stream.ReadUInt32();
			numAudioTracks = stream.ReadUInt32();

			if (version == 'k')
				stream.ReadUInt32();

			if (totalFrames == 0 || totalFrames > ushort.MaxValue)
				throw new InvalidDataException($"Invalid Bink frame count: {totalFrames}.");
			if (width == 0 || height == 0 || width > 7680 || height > 4800)
				throw new InvalidDataException($"Invalid Bink dimensions: {width}x{height}.");
			if (fpsNum == 0 || fpsDen == 0)
				throw new InvalidDataException($"Invalid Bink framerate: {fpsNum}/{fpsDen}.");

			FrameCount = (ushort)totalFrames;
			Width = (ushort)width;
			Height = (ushort)height;
			Framerate = (byte)Math.Clamp((int)Math.Round((double)fpsNum / fpsDen), 1, 255);
			hasAlpha = (videoFlags & BinkFlagAlpha) != 0;
			swapPlanes = version >= 'h';

			var audioSampleRate = 0;
			var audioChannels = 0;
			var audioIsDct = false;

			if (numAudioTracks > 0)
			{
				// Skip max decoded buffer sizes
				stream.Seek(4 * numAudioTracks, SeekOrigin.Current);

				for (var t = 0; t < numAudioTracks; t++)
				{
					var sr = stream.ReadUInt16();
					var af = stream.ReadUInt16();
					if (t == 0)
					{
						audioSampleRate = sr;
						audioChannels = (af & BinkAudStereo) != 0 ? 2 : 1;
						audioIsDct = (af & BinkAudUseDct) != 0;
					}
				}

				// Skip track IDs
				stream.Seek(4 * numAudioTracks, SeekOrigin.Current);
			}

			// Read frame index table (totalFrames + 1 uint32 entries)
			frameOffsets = new uint[totalFrames];
			frameSizes = new uint[totalFrames];
			var nextPos = stream.ReadUInt32();
			uint largestSize = maxFrameSize;
			for (var i = 0; i < totalFrames; i++)
			{
				var pos = nextPos & ~1u;
				if (i == totalFrames - 1)
					nextPos = fileSize;
				else
					nextPos = stream.ReadUInt32();

				var endPos = nextPos & ~1u;
				if (endPos < pos)
					throw new InvalidDataException($"Invalid Bink frame index at frame {i}.");

				frameOffsets[i] = pos;
				frameSizes[i] = endPos - pos;
				if (frameSizes[i] > largestSize)
					largestSize = frameSizes[i];
			}

			packetBuf = new byte[Math.Max(largestSize + 16, 4096)];

			// Allocate YUV420P buffers with even-block padding so 16x16 SCALED_BLOCK never overflows edge blocks
			var bwY = ((Width + 7) >> 3);
			var bhY = ((Height + 7) >> 3);
			var bwUV = ((Width + 15) >> 4);
			var bhUV = ((Height + 15) >> 4);

			strideY = ((bwY + 1) & ~1) * 8;
			var rowsY = ((bhY + 1) & ~1) * 8;
			strideUV = ((bwUV + 1) & ~1) * 8;
			var rowsUV = ((bhUV + 1) & ~1) * 8;

			currPlanes[0] = new byte[strideY * rowsY];
			prevPlanes[0] = new byte[strideY * rowsY];
			currPlanes[1] = new byte[strideUV * rowsUV];
			prevPlanes[1] = new byte[strideUV * rowsUV];
			currPlanes[2] = new byte[strideUV * rowsUV];
			prevPlanes[2] = new byte[strideUV * rowsUV];

			// Allocate bundles (same upper bound as FFmpeg init_bundles)
			var totalBlocks = bwY * bhY;
			for (var i = 0; i < NbSrc; i++)
			{
				bundles[i] = new Bundle();
				if (i == SrcIntraDc || i == SrcInterDc)
					bundles[i].Shorts = new short[totalBlocks * 32 + 64];
				else
					bundles[i].Bytes = new byte[totalBlocks * 64 + 64];
			}

			for (var i = 0; i < 16; i++)
				colHigh[i] = new HuffmanTree();

			if (useFramePadding)
			{
				paddedWidth = Exts.NextPowerOf2(Width);
				var paddedHeight = Exts.NextPowerOf2(Height);
				CurrentFrameData = new byte[paddedWidth * paddedHeight * 4];
			}
			else
			{
				paddedWidth = Width;
				CurrentFrameData = new byte[Width * Height * 4];
			}

			// Pre-decode track 0 audio into 16-bit PCM for OpenRA's VideoPlayerWidget / Game.Sound.PlayVideo
			if (numAudioTracks > 0 && audioSampleRate > 0 && !audioIsDct)
			{
				AudioChannels = audioChannels;
				SampleBits = 16;
				SampleRate = audioSampleRate;
				AudioData = DecodeAllAudioTrack0(audioSampleRate, audioChannels);
				HasAudio = AudioData.Length > 0;
			}
			else
			{
				AudioData = Array.Empty<byte>();
				HasAudio = false;
			}

			Reset();
		}

		byte[] DecodeAllAudioTrack0(int sampleRate, int channels)
		{
			var audioDec = new BinkAudioDecoder(sampleRate, channels);
			using var pcm = new MemoryStream(FrameCount * sampleRate / Math.Max((int)Framerate, 1) * channels * 2);

			for (var f = 0; f < FrameCount; f++)
			{
				var frameLen = (int)frameSizes[f];
				if (frameLen < 4)
					continue;

				stream.Seek(streamStart + frameOffsets[f], SeekOrigin.Begin);
				var remain = frameLen;
				for (var t = 0; t < numAudioTracks; t++)
				{
					if (remain < 4)
						break;

					var audioLen = (int)stream.ReadUInt32();
					remain -= 4;
					if (audioLen < 0 || audioLen > remain)
						break;

					if (t == 0 && audioLen >= 4)
					{
						ReadExact(packetBuf, 0, audioLen);
						audioDec.DecodePacket(packetBuf, 0, audioLen, pcm);
					}
					else if (audioLen > 0)
					{
						stream.Seek(audioLen, SeekOrigin.Current);
					}

					remain -= audioLen;
				}
			}

			return pcm.ToArray();
		}

		void ReadExact(byte[] buf, int offset, int count)
		{
			var total = 0;
			while (total < count)
			{
				var n = stream.Read(buf, offset + total, count - total);
				if (n <= 0)
					break;
				total += n;
			}
		}

		public void Reset()
		{
			CurrentFrameIndex = 0;
			hasPrevFrame = false;
			Array.Clear(currPlanes[0], 0, currPlanes[0].Length);
			Array.Clear(currPlanes[1], 0, currPlanes[1].Length);
			Array.Clear(currPlanes[2], 0, currPlanes[2].Length);
			Array.Clear(prevPlanes[0], 0, prevPlanes[0].Length);
			Array.Clear(prevPlanes[1], 0, prevPlanes[1].Length);
			Array.Clear(prevPlanes[2], 0, prevPlanes[2].Length);

			DecodeFrameAt(0);
		}

		public void AdvanceFrame()
		{
			CurrentFrameIndex++;
			if (CurrentFrameIndex >= FrameCount)
				return;

			DecodeFrameAt(CurrentFrameIndex);
		}

		void DecodeFrameAt(int frameIdx)
		{
			var frameLen = (int)frameSizes[frameIdx];
			if (frameLen <= 0)
				return;

			stream.Seek(streamStart + frameOffsets[frameIdx], SeekOrigin.Begin);
			var remain = frameLen;

			// Skip audio packets at the start of the frame
			for (var t = 0; t < numAudioTracks; t++)
			{
				if (remain < 4)
					return;

				var audioLen = (int)stream.ReadUInt32();
				remain -= 4;
				if (audioLen < 0 || audioLen > remain)
					return;

				if (audioLen > 0)
					stream.Seek(audioLen, SeekOrigin.Current);
				remain -= audioLen;
			}

			if (remain <= 0)
				return;

			ReadExact(packetBuf, 0, remain);
			var gb = new BinkBitReader(packetBuf, 0, remain);

			if (hasAlpha)
			{
				if (version >= 'i')
					gb.SkipBits(32);
				// Skip/decode alpha if ever present (none in RA2 1.006)
				DecodePlane(gb, 0, false);
			}

			if (version >= 'i')
				gb.SkipBits(32);

			for (var plane = 0; plane < 3; plane++)
			{
				var planeIdx = (plane == 0 || !swapPlanes) ? plane : (plane ^ 3);
				if (!DecodePlane(gb, planeIdx, plane != 0))
					break;
				if (gb.BitsLeft <= 0)
					break;
			}

			ConvertYuv420ToBgra();

			// Swap currPlanes and prevPlanes for next inter-frame
			for (var p = 0; p < 3; p++)
			{
				var tmp = prevPlanes[p];
				prevPlanes[p] = currPlanes[p];
				currPlanes[p] = tmp;
			}

			hasPrevFrame = true;
		}

		void InitLengths(int planeWidth, int bw)
		{
			var w = (Math.Max(planeWidth, 8) + 7) & ~7;
			bundles[SrcBlockTypes].Len = BitOperations.Log2((uint)((w >> 3) + 511)) + 1;
			bundles[SrcSubBlockTypes].Len = BitOperations.Log2((uint)((w >> 4) + 511)) + 1;
			bundles[SrcColors].Len = BitOperations.Log2((uint)(bw * 64 + 511)) + 1;
			var dcLen = BitOperations.Log2((uint)((w >> 3) + 511)) + 1;
			bundles[SrcIntraDc].Len = dcLen;
			bundles[SrcInterDc].Len = dcLen;
			bundles[SrcXOff].Len = dcLen;
			bundles[SrcYOff].Len = dcLen;
			bundles[SrcPattern].Len = BitOperations.Log2((uint)((bw << 3) + 511)) + 1;
			bundles[SrcRun].Len = BitOperations.Log2((uint)(bw * 48 + 511)) + 1;
		}

		static byte GetHuff(BinkBitReader gb, HuffmanTree tree)
		{
			var vlcNum = tree.VlcNum;
			var entry = BinkData.VlcTables[vlcNum][gb.PeekBits(BinkData.VlcMaxBits[vlcNum])];
			gb.SkipBits(entry.Bits);
			return tree.Syms[entry.Symbol];
		}

		static void MergeLists(BinkBitReader gb, byte[] dst, int dstOff, byte[] src, int srcOff, int size)
		{
			var s1 = srcOff;
			var s2 = srcOff + size;
			var n1 = size;
			var n2 = size;
			var d = dstOff;

			do
			{
				if (gb.ReadBit() == 0)
				{
					dst[d++] = src[s1++];
					n1--;
				}
				else
				{
					dst[d++] = src[s2++];
					n2--;
				}
			}
			while (n1 > 0 && n2 > 0);

			while (n1-- > 0)
				dst[d++] = src[s1++];
			while (n2-- > 0)
				dst[d++] = src[s2++];
		}

		bool ReadTree(BinkBitReader gb, HuffmanTree tree)
		{
			if (gb.BitsLeft < 4)
				return false;

			tree.VlcNum = (int)gb.ReadBits(4);
			if (tree.VlcNum == 0)
			{
				for (var i = 0; i < 16; i++)
					tree.Syms[i] = (byte)i;
				return true;
			}

			if (gb.ReadBit() != 0)
			{
				Array.Clear(tmpTree1, 0, 16);
				var len = (int)gb.ReadBits(3);
				for (var i = 0; i <= len; i++)
				{
					var sym = (byte)gb.ReadBits(4);
					tree.Syms[i] = sym;
					tmpTree1[sym] = 1;
				}

				for (var i = 0; i < 16 && len < 15; i++)
					if (tmpTree1[i] == 0)
						tree.Syms[++len] = (byte)i;
			}
			else
			{
				var len = (int)gb.ReadBits(2);
				var input = tmpTree1;
				var output = tmpTree2;
				for (var i = 0; i < 16; i++)
					input[i] = (byte)i;

				for (var i = 0; i <= len; i++)
				{
					var size = 1 << i;
					for (var t = 0; t < 16; t += size << 1)
						MergeLists(gb, output, t, input, t, size);

					var swap = input;
					input = output;
					output = swap;
				}

				Array.Copy(input, 0, tree.Syms, 0, 16);
			}

			return true;
		}

		bool ReadBundle(BinkBitReader gb, int bundleNum)
		{
			if (bundleNum == SrcColors)
			{
				for (var i = 0; i < 16; i++)
					if (!ReadTree(gb, colHigh[i]))
						return false;
				colLastVal = 0;
			}

			if (bundleNum != SrcIntraDc && bundleNum != SrcInterDc)
			{
				if (!ReadTree(gb, bundles[bundleNum].Tree))
					return false;
			}

			bundles[bundleNum].CurDec = 0;
			bundles[bundleNum].CurPtr = 0;
			return true;
		}

		static bool CheckReadVal(BinkBitReader gb, Bundle b, out int t)
		{
			t = 0;
			if (b.CurDec < 0 || b.CurDec > b.CurPtr)
				return false;

			t = (int)gb.ReadBits(b.Len);
			if (t == 0)
			{
				b.CurDec = -1;
				return false;
			}

			return true;
		}

		bool ReadBlockTypes(BinkBitReader gb, Bundle b)
		{
			if (!CheckReadVal(gb, b, out var t))
				return true;

			if (version == 'k')
			{
				t ^= 0xBB;
				if (t == 0)
				{
					b.CurDec = -1;
					return true;
				}
			}

			var decEnd = b.CurDec + t;
			if (decEnd > b.Bytes.Length || gb.BitsLeft < 1)
				return false;

			if (gb.ReadBit() != 0)
			{
				var v = (byte)gb.ReadBits(4);
				Array.Fill(b.Bytes, v, b.CurDec, t);
				b.CurDec = decEnd;
			}
			else
			{
				byte last = 0;
				while (b.CurDec < decEnd)
				{
					var v = GetHuff(gb, b.Tree);
					if (v < 12)
					{
						last = v;
						b.Bytes[b.CurDec++] = v;
					}
					else
					{
						var run = BinkData.RleLens[v - 12];
						if (decEnd - b.CurDec < run)
							return false;
						Array.Fill(b.Bytes, last, b.CurDec, run);
						b.CurDec += run;
					}
				}
			}

			return true;
		}

		bool ReadColors(BinkBitReader gb, Bundle b)
		{
			if (!CheckReadVal(gb, b, out var t))
				return true;

			var decEnd = b.CurDec + t;
			if (decEnd > b.Bytes.Length || gb.BitsLeft < 1)
				return false;

			if (gb.ReadBit() != 0)
			{
				colLastVal = GetHuff(gb, colHigh[colLastVal]);
				var v = (colLastVal << 4) | GetHuff(gb, b.Tree);
				if (version < 'i')
				{
					var sign = ((sbyte)v) >> 7;
					v = (((v & 0x7F) ^ sign) - sign) + 0x80;
				}

				Array.Fill(b.Bytes, (byte)v, b.CurDec, t);
				b.CurDec = decEnd;
			}
			else
			{
				while (b.CurDec < decEnd)
				{
					if (gb.BitsLeft < 2)
						return false;
					colLastVal = GetHuff(gb, colHigh[colLastVal]);
					var v = (colLastVal << 4) | GetHuff(gb, b.Tree);
					if (version < 'i')
					{
						var sign = ((sbyte)v) >> 7;
						v = (((v & 0x7F) ^ sign) - sign) + 0x80;
					}

					b.Bytes[b.CurDec++] = (byte)v;
				}
			}

			return true;
		}

		static bool ReadPatterns(BinkBitReader gb, Bundle b)
		{
			if (!CheckReadVal(gb, b, out var t))
				return true;

			var decEnd = b.CurDec + t;
			if (decEnd > b.Bytes.Length)
				return false;

			while (b.CurDec < decEnd)
			{
				if (gb.BitsLeft < 2)
					return false;
				var lo = GetHuff(gb, b.Tree);
				var hi = GetHuff(gb, b.Tree);
				b.Bytes[b.CurDec++] = (byte)(lo | (hi << 4));
			}

			return true;
		}

		static bool ReadMotionValues(BinkBitReader gb, Bundle b)
		{
			if (!CheckReadVal(gb, b, out var t))
				return true;

			var decEnd = b.CurDec + t;
			if (decEnd > b.Bytes.Length || gb.BitsLeft < 1)
				return false;

			if (gb.ReadBit() != 0)
			{
				var v = (int)gb.ReadBits(4);
				if (v != 0)
				{
					var sign = -gb.ReadBit();
					v = (v ^ sign) - sign;
				}

				Array.Fill(b.Bytes, unchecked((byte)v), b.CurDec, t);
				b.CurDec = decEnd;
			}
			else
			{
				while (b.CurDec < decEnd)
				{
					int v = GetHuff(gb, b.Tree);
					if (v != 0)
					{
						var sign = -gb.ReadBit();
						v = (v ^ sign) - sign;
					}

					b.Bytes[b.CurDec++] = unchecked((byte)v);
				}
			}

			return true;
		}

		static bool ReadRuns(BinkBitReader gb, Bundle b)
		{
			if (!CheckReadVal(gb, b, out var t))
				return true;

			var decEnd = b.CurDec + t;
			if (decEnd > b.Bytes.Length || gb.BitsLeft < 1)
				return false;

			if (gb.ReadBit() != 0)
			{
				var v = (byte)gb.ReadBits(4);
				Array.Fill(b.Bytes, v, b.CurDec, t);
				b.CurDec = decEnd;
			}
			else
			{
				while (b.CurDec < decEnd)
					b.Bytes[b.CurDec++] = GetHuff(gb, b.Tree);
			}

			return true;
		}

		static bool ReadDcs(BinkBitReader gb, Bundle b, int startBits, int hasSign)
		{
			if (!CheckReadVal(gb, b, out var len))
				return true;

			if (gb.BitsLeft < startBits - hasSign || b.CurDec + len > b.Shorts.Length)
				return false;

			var v = (int)gb.ReadBits(startBits - hasSign);
			if (v != 0 && hasSign != 0)
			{
				var sign = -gb.ReadBit();
				v = (v ^ sign) - sign;
			}

			b.Shorts[b.CurDec++] = (short)v;
			len--;

			for (var i = 0; i < len; i += 8)
			{
				var len2 = Math.Min(len - i, 8);
				var bsize = (int)gb.ReadBits(4);
				if (bsize != 0)
				{
					for (var j = 0; j < len2; j++)
					{
						var v2 = (int)gb.ReadBits(bsize);
						if (v2 != 0)
						{
							var sign = -gb.ReadBit();
							v2 = (v2 ^ sign) - sign;
						}

						v += v2;
						if (v < short.MinValue || v > short.MaxValue)
							return false;
						b.Shorts[b.CurDec++] = (short)v;
					}
				}
				else
				{
					for (var j = 0; j < len2; j++)
						b.Shorts[b.CurDec++] = (short)v;
				}
			}

			return true;
		}

		int GetValue(int bundle)
		{
			var b = bundles[bundle];
			if (bundle < SrcXOff || bundle == SrcRun)
				return b.Bytes[b.CurPtr++];
			if (bundle == SrcXOff || bundle == SrcYOff)
				return (sbyte)b.Bytes[b.CurPtr++];
			return b.Shorts[b.CurPtr++];
		}

		int ReadDctCoeffs(BinkBitReader gb, int[] block, out int coefCount)
		{
			coefCount = 0;
			if (gb.BitsLeft < 4)
				return -1;

			var listStart = 64;
			var listEnd = 64;
			coefList[listEnd] = 4; modeList[listEnd++] = 0;
			coefList[listEnd] = 24; modeList[listEnd++] = 0;
			coefList[listEnd] = 44; modeList[listEnd++] = 0;
			coefList[listEnd] = 1; modeList[listEnd++] = 3;
			coefList[listEnd] = 2; modeList[listEnd++] = 3;
			coefList[listEnd] = 3; modeList[listEnd++] = 3;

			for (var bits = (int)gb.ReadBits(4) - 1; bits >= 0; bits--)
			{
				var listPos = listStart;
				while (listPos < listEnd)
				{
					if ((modeList[listPos] | coefList[listPos]) == 0 || gb.ReadBit() == 0)
					{
						listPos++;
						continue;
					}

					var ccoef = coefList[listPos];
					var mode = modeList[listPos];
					switch (mode)
					{
						case 0:
							coefList[listPos] = ccoef + 4;
							modeList[listPos] = 1;
							goto case 2;
						case 2:
							if (mode == 2)
							{
								coefList[listPos] = 0;
								modeList[listPos++] = 0;
							}

							for (var i = 0; i < 4; i++, ccoef++)
							{
								if (gb.ReadBit() != 0)
								{
									coefList[--listStart] = ccoef;
									modeList[listStart] = 3;
								}
								else
								{
									int t;
									if (bits == 0)
										t = 1 - (gb.ReadBit() << 1);
									else
									{
										t = (int)gb.ReadBits(bits) | (1 << bits);
										var sign = -gb.ReadBit();
										t = (t ^ sign) - sign;
									}

									block[BinkData.Scan[ccoef]] = t;
									coefIdx[coefCount++] = ccoef;
								}
							}

							break;
						case 1:
							modeList[listPos] = 2;
							for (var i = 0; i < 3; i++)
							{
								ccoef += 4;
								coefList[listEnd] = ccoef;
								modeList[listEnd++] = 2;
							}

							break;
						case 3:
							{
								int t;
								if (bits == 0)
									t = 1 - (gb.ReadBit() << 1);
								else
								{
									t = (int)gb.ReadBits(bits) | (1 << bits);
									var sign = -gb.ReadBit();
									t = (t ^ sign) - sign;
								}

								block[BinkData.Scan[ccoef]] = t;
								coefIdx[coefCount++] = ccoef;
								coefList[listPos] = 0;
								modeList[listPos++] = 0;
							}

							break;
					}
				}
			}

			return (int)gb.ReadBits(4);
		}

		void UnquantizeDctCoeffs(int[] block, int[] quant, int coefCount)
		{
			block[0] = unchecked((int)((uint)block[0] * (uint)quant[0])) >> 11;
			for (var i = 0; i < coefCount; i++)
			{
				var idx = coefIdx[i];
				var sIdx = BinkData.Scan[idx];
				block[sIdx] = unchecked((int)((uint)block[sIdx] * (uint)quant[idx])) >> 11;
			}
		}

		void ReadResidue(BinkBitReader gb, short[] block, int masksCount)
		{
			var listStart = 64;
			var listEnd = 64;
			var nzCount = 0;

			coefList[listEnd] = 4; modeList[listEnd++] = 0;
			coefList[listEnd] = 24; modeList[listEnd++] = 0;
			coefList[listEnd] = 44; modeList[listEnd++] = 0;
			coefList[listEnd] = 0; modeList[listEnd++] = 2;

			for (var mask = 1 << (int)gb.ReadBits(3); mask != 0; mask >>= 1)
			{
				for (var i = 0; i < nzCount; i++)
				{
					if (gb.ReadBit() == 0)
						continue;
					var idx = nzCoeff[i];
					if (block[idx] < 0)
						block[idx] -= (short)mask;
					else
						block[idx] += (short)mask;
					if (--masksCount < 0)
						return;
				}

				var listPos = listStart;
				while (listPos < listEnd)
				{
					if ((coefList[listPos] | modeList[listPos]) == 0 || gb.ReadBit() == 0)
					{
						listPos++;
						continue;
					}

					var ccoef = coefList[listPos];
					var mode = modeList[listPos];
					switch (mode)
					{
						case 0:
							coefList[listPos] = ccoef + 4;
							modeList[listPos] = 1;
							goto case 2;
						case 2:
							if (mode == 2)
							{
								coefList[listPos] = 0;
								modeList[listPos++] = 0;
							}

							for (var i = 0; i < 4; i++, ccoef++)
							{
								if (gb.ReadBit() != 0)
								{
									coefList[--listStart] = ccoef;
									modeList[listStart] = 3;
								}
								else
								{
									var sIdx = BinkData.Scan[ccoef];
									nzCoeff[nzCount++] = sIdx;
									var sign = -gb.ReadBit();
									block[sIdx] = (short)((mask ^ sign) - sign);
									if (--masksCount < 0)
										return;
								}
							}

							break;
						case 1:
							modeList[listPos] = 2;
							for (var i = 0; i < 3; i++)
							{
								ccoef += 4;
								coefList[listEnd] = ccoef;
								modeList[listEnd++] = 2;
							}

							break;
						case 3:
							{
								var sIdx = BinkData.Scan[ccoef];
								nzCoeff[nzCount++] = sIdx;
								var sign = -gb.ReadBit();
								block[sIdx] = (short)((mask ^ sign) - sign);
								coefList[listPos] = 0;
								modeList[listPos++] = 0;
								if (--masksCount < 0)
									return;
							}

							break;
					}
				}
			}
		}

		static void CopyBlock8x8(byte[] dst, int dstOff, byte[] src, int srcOff, int stride)
		{
			if (srcOff < 0 || srcOff + 7 * stride + 8 > src.Length)
				return;

			for (var r = 0; r < 8; r++)
				Buffer.BlockCopy(src, srcOff + r * stride, dst, dstOff + r * stride, 8);
		}

		static void FillBlockPixels(byte[] dst, int dstOff, byte value, int stride, int size)
		{
			for (var r = 0; r < size; r++)
				Array.Fill(dst, value, dstOff + r * stride, size);
		}

		bool DecodePlane(BinkBitReader gb, int planeIdx, bool isChroma)
		{
			var stride = isChroma ? strideUV : strideY;
			var bw = isChroma ? ((Width + 15) >> 4) : ((Width + 7) >> 3);
			var bh = isChroma ? ((Height + 15) >> 4) : ((Height + 7) >> 3);
			var pWidth = isChroma ? (Width >> 1) : Width;
			var pHeight = isChroma ? (Height >> 1) : Height;

			var dstPlane = currPlanes[planeIdx];
			var prevPlane = hasPrevFrame ? prevPlanes[planeIdx] : dstPlane;

			if (version == 'k' && gb.ReadBit() != 0)
			{
				var fill = (byte)gb.ReadBits(8);
				for (var y = 0; y < pHeight; y++)
					Array.Fill(dstPlane, fill, y * stride, pWidth);
				gb.Align32();
				return true;
			}

			InitLengths(pWidth, bw);
			for (var i = 0; i < NbSrc; i++)
				if (!ReadBundle(gb, i))
					return false;

			for (var i = 0; i < 64; i++)
				coordMap[i] = (i & 7) + (i >> 3) * stride;

			for (var by = 0; by < bh; by++)
			{
				if (!ReadBlockTypes(gb, bundles[SrcBlockTypes])) return false;
				if (!ReadBlockTypes(gb, bundles[SrcSubBlockTypes])) return false;
				if (!ReadColors(gb, bundles[SrcColors])) return false;
				if (!ReadPatterns(gb, bundles[SrcPattern])) return false;
				if (!ReadMotionValues(gb, bundles[SrcXOff])) return false;
				if (!ReadMotionValues(gb, bundles[SrcYOff])) return false;
				if (!ReadDcs(gb, bundles[SrcIntraDc], DcStartBits, 0)) return false;
				if (!ReadDcs(gb, bundles[SrcInterDc], DcStartBits, 1)) return false;
				if (!ReadRuns(gb, bundles[SrcRun])) return false;

				var rowBase = 8 * by * stride;
				for (var bx = 0; bx < bw; bx++)
				{
					var dstOff = rowBase + bx * 8;
					var prevOff = dstOff;
					var blk = GetValue(SrcBlockTypes);

					if (((by & 1) != 0 || (bx & 1) != 0) && blk == ScaledBlock)
					{
						bx++;
						continue;
					}

					switch (blk)
					{
						case SkipBlock:
							CopyBlock8x8(dstPlane, dstOff, prevPlane, prevOff, stride);
							break;

						case ScaledBlock:
							{
								var subBlk = GetValue(SrcSubBlockTypes);
								switch (subBlk)
								{
									case RunBlock:
										{
											if (gb.BitsLeft < 4)
												return false;
											var scan = BinkData.Patterns[gb.ReadBits(4)];
											var scanPos = 0;
											var i = 0;
											do
											{
												var run = GetValue(SrcRun) + 1;
												i += run;
												if (i > 64)
													return false;

												if (gb.ReadBit() != 0)
												{
													var v = (byte)GetValue(SrcColors);
													for (var j = 0; j < run; j++)
														ublock[scan[scanPos++]] = v;
												}
												else
												{
													for (var j = 0; j < run; j++)
														ublock[scan[scanPos++]] = (byte)GetValue(SrcColors);
												}
											}
											while (i < 63);

											if (i == 63)
												ublock[scan[scanPos]] = (byte)GetValue(SrcColors);
										}

										break;

									case IntraBlock:
										{
											Array.Clear(dctBlock, 0, 64);
											dctBlock[0] = GetValue(SrcIntraDc);
											var qIdx = ReadDctCoeffs(gb, dctBlock, out var cCount);
											if (qIdx < 0)
												return false;
											UnquantizeDctCoeffs(dctBlock, BinkData.IntraQuant[qIdx], cCount);
											BinkData.IdctPut(ublock, 0, 8, dctBlock, idctTemp);
										}

										break;

									case FillBlock:
										FillBlockPixels(dstPlane, dstOff, (byte)GetValue(SrcColors), stride, 16);
										break;

									case PatternBlock:
										{
											var c0 = (byte)GetValue(SrcColors);
											var c1 = (byte)GetValue(SrcColors);
											for (var j = 0; j < 8; j++)
											{
												var pat = GetValue(SrcPattern);
												var uOff = j * 8;
												for (var i = 0; i < 8; i++, pat >>= 1)
													ublock[uOff + i] = (pat & 1) != 0 ? c1 : c0;
											}
										}

										break;

									case RawBlock:
										{
											var cb = bundles[SrcColors];
											Buffer.BlockCopy(cb.Bytes, cb.CurPtr, ublock, 0, 64);
											cb.CurPtr += 64;
										}

										break;

									default:
										return false;
								}

								if (subBlk != FillBlock)
									BinkData.ScaleBlock(ublock, dstPlane, dstOff, stride);

								bx++;
							}

							break;

						case MotionBlock:
							{
								var xoff = GetValue(SrcXOff);
								var yoff = GetValue(SrcYOff);
								CopyBlock8x8(dstPlane, dstOff, prevPlane, prevOff + xoff + yoff * stride, stride);
							}

							break;

						case RunBlock:
							{
								var scan = BinkData.Patterns[gb.ReadBits(4)];
								var scanPos = 0;
								var i = 0;
								do
								{
									var run = GetValue(SrcRun) + 1;
									i += run;
									if (i > 64)
										return false;

									if (gb.ReadBit() != 0)
									{
										var v = (byte)GetValue(SrcColors);
										for (var j = 0; j < run; j++)
											dstPlane[dstOff + coordMap[scan[scanPos++]]] = v;
									}
									else
									{
										for (var j = 0; j < run; j++)
											dstPlane[dstOff + coordMap[scan[scanPos++]]] = (byte)GetValue(SrcColors);
									}
								}
								while (i < 63);

								if (i == 63)
									dstPlane[dstOff + coordMap[scan[scanPos]]] = (byte)GetValue(SrcColors);
							}

							break;

						case ResidueBlock:
							{
								var xoff = GetValue(SrcXOff);
								var yoff = GetValue(SrcYOff);
								CopyBlock8x8(dstPlane, dstOff, prevPlane, prevOff + xoff + yoff * stride, stride);
								Array.Clear(resBlock, 0, 64);
								var masks = (int)gb.ReadBits(7);
								ReadResidue(gb, resBlock, masks);
								BinkData.AddPixels8(dstPlane, dstOff, stride, resBlock);
							}

							break;

						case IntraBlock:
							{
								Array.Clear(dctBlock, 0, 64);
								dctBlock[0] = GetValue(SrcIntraDc);
								var qIdx = ReadDctCoeffs(gb, dctBlock, out var cCount);
								if (qIdx < 0)
									return false;
								UnquantizeDctCoeffs(dctBlock, BinkData.IntraQuant[qIdx], cCount);
								BinkData.IdctPut(dstPlane, dstOff, stride, dctBlock, idctTemp);
							}

							break;

						case FillBlock:
							FillBlockPixels(dstPlane, dstOff, (byte)GetValue(SrcColors), stride, 8);
							break;

						case InterBlock:
							{
								var xoff = GetValue(SrcXOff);
								var yoff = GetValue(SrcYOff);
								CopyBlock8x8(dstPlane, dstOff, prevPlane, prevOff + xoff + yoff * stride, stride);
								Array.Clear(dctBlock, 0, 64);
								dctBlock[0] = GetValue(SrcInterDc);
								var qIdx = ReadDctCoeffs(gb, dctBlock, out var cCount);
								if (qIdx < 0)
									return false;
								UnquantizeDctCoeffs(dctBlock, BinkData.InterQuant[qIdx], cCount);
								BinkData.IdctAdd(dstPlane, dstOff, stride, dctBlock, idctTemp);
							}

							break;

						case PatternBlock:
							{
								var c0 = (byte)GetValue(SrcColors);
								var c1 = (byte)GetValue(SrcColors);
								for (var i = 0; i < 8; i++)
								{
									var pat = GetValue(SrcPattern);
									var rowOff = dstOff + i * stride;
									for (var j = 0; j < 8; j++, pat >>= 1)
										dstPlane[rowOff + j] = (pat & 1) != 0 ? c1 : c0;
								}
							}

							break;

						case RawBlock:
							{
								var cb = bundles[SrcColors];
								for (var i = 0; i < 8; i++)
									Buffer.BlockCopy(cb.Bytes, cb.CurPtr + i * 8, dstPlane, dstOff + i * stride, 8);
								cb.CurPtr += 64;
							}

							break;

						default:
							return false;
					}
				}
			}

			gb.Align32();
			return true;
		}

		void ConvertYuv420ToBgra()
		{
			var planeY = currPlanes[0];
			var planeU = currPlanes[1];
			var planeV = currPlanes[2];
			var dst = CurrentFrameData;
			var w = Width;
			var h = Height;
			var dstStride = paddedWidth * 4;

			for (var y = 0; y < h; y++)
			{
				var yRow = y * strideY;
				var uvRow = (y >> 1) * strideUV;
				var dRow = y * dstStride;

				for (var x = 0; x < w; x++)
				{
					var c = planeY[yRow + x] - 16;
					var uvIdx = uvRow + (x >> 1);
					var d = planeU[uvIdx] - 128;
					var e = planeV[uvIdx] - 128;

					var y298 = 298 * c + 128;
					var r = (y298 + 409 * e) >> 8;
					var g = (y298 - 100 * d - 208 * e) >> 8;
					var b = (y298 + 516 * d) >> 8;

					var di = dRow + x * 4;
					dst[di] = (byte)(b < 0 ? 0 : (b > 255 ? 255 : b));
					dst[di + 1] = (byte)(g < 0 ? 0 : (g > 255 ? 255 : g));
					dst[di + 2] = (byte)(r < 0 ? 0 : (r > 255 ? 255 : r));
					dst[di + 3] = 255;
				}
			}
		}
	}
}
