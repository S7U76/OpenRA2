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
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace OpenRA.Mods.RA2.FileFormats.Mpr
{
	public enum MprPackCompression
	{
		Format80,
		Lzo1xOrFormat80
	}

	/// <summary>
	/// Decodes Westwood Base64 + chunk-framed packed sections ([IsoMapPack5], [OverlayPack],
	/// [OverlayDataPack], [PreviewPack]) with bounds-checked LZO1X-1 and Format80 decompression.
	/// </summary>
	public static class MprPackDecoder
	{
		const int DefaultMaxOutputBytes = 16 * 1024 * 1024;

		public static byte[] DecodeSection(
			MprIniSection section,
			MprPackCompression compression,
			string sourceName = null,
			Action<string> logWarning = null,
			int maxOutputBytes = DefaultMaxOutputBytes)
		{
			if (section == null || section.Entries.Count == 0)
				return Array.Empty<byte>();

			var label = string.IsNullOrEmpty(sourceName) ? "<memory>" : sourceName;
			var rawBytes = DecodeBase64Entries(section, label, logWarning);
			if (rawBytes.Length == 0)
				return Array.Empty<byte>();

			return DecodeFramedChunks(rawBytes, section.Name, compression, label, logWarning, maxOutputBytes);
		}

		public static byte[] DecodeFramedChunks(
			ReadOnlySpan<byte> framedData,
			string sectionName,
			MprPackCompression compression,
			string sourceName = null,
			Action<string> logWarning = null,
			int maxOutputBytes = DefaultMaxOutputBytes)
		{
			var label = string.IsNullOrEmpty(sourceName) ? "<memory>" : sourceName;
			using var output = new MemoryStream();
			var pos = 0;
			var chunkIndex = 0;

			while (pos < framedData.Length)
			{
				if (pos + 4 > framedData.Length)
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] chunk {chunkIndex}: truncated 4-byte chunk header ({framedData.Length - pos} trailing bytes), stopping.");
					break;
				}

				int compressedLen = BinaryPrimitives.ReadUInt16LittleEndian(framedData.Slice(pos, 2));
				int uncompressedLen = BinaryPrimitives.ReadUInt16LittleEndian(framedData.Slice(pos + 2, 2));
				pos += 4;

				if (compressedLen == 0 || uncompressedLen == 0)
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] chunk {chunkIndex}: zero-length chunk ({compressedLen} -> {uncompressedLen}), stopping.");
					break;
				}

				if (output.Length + uncompressedLen > maxOutputBytes)
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] chunk {chunkIndex}: output exceeds safety limit ({maxOutputBytes} bytes), stopping.");
					break;
				}

				var available = framedData.Length - pos;
				var sliceLen = Math.Min(compressedLen, available);
				if (sliceLen < compressedLen)
					logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] chunk {chunkIndex}: truncated payload (expected {compressedLen} bytes, got {sliceLen}).");

				var srcChunk = framedData.Slice(pos, sliceLen);
				pos += sliceLen;

				var destChunk = new byte[uncompressedLen];
				bool ok;
				int written;
				string err;

				if (compression == MprPackCompression.Lzo1xOrFormat80)
				{
					ok = TryDecodeLzo1x(srcChunk, destChunk, out written, out err);
					if (!ok)
					{
						Array.Clear(destChunk, 0, destChunk.Length);
						if (MprFormat80Decoder.TryDecode(srcChunk, destChunk, out var f80Written, out _))
						{
							ok = true;
							written = f80Written;
						}
					}
				}
				else
				{
					ok = MprFormat80Decoder.TryDecode(srcChunk, destChunk, out written, out err);
				}

				if (!ok)
					logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] chunk {chunkIndex}: corrupt compressed data ({err}), keeping {written}/{uncompressedLen} bytes.");

				output.Write(destChunk, 0, destChunk.Length);
				chunkIndex++;
			}

			return output.ToArray();
		}

		/// <summary>
		/// Safe, fully bounds-checked managed LZO1X-1 decompressor matching Westwood RA2 IsoMapPack5/PreviewPack chunks.
		/// </summary>
		public static bool TryDecodeLzo1x(ReadOnlySpan<byte> src, Span<byte> dest, out int bytesWritten, out string error)
		{
			bytesWritten = 0;
			error = null;

			if (src.IsEmpty)
			{
				error = "Empty LZO1X input.";
				return false;
			}

			var ip = 0;
			var op = 0;
			var t = 0;
			int mPos;
			var gtFirstLiteralRun = false;
			var gtMatch = false;
			var gtMatchDone = false;

			if (src[0] > 17)
			{
				t = src[ip++] - 17;
				if (t < 4)
				{
					if (!CopyLiterals(src, ref ip, dest, ref op, t, out error))
					{
						bytesWritten = op;
						return false;
					}

					if (ip >= src.Length)
					{
						bytesWritten = op;
						error = "Truncated LZO1X stream after initial match_next.";
						return false;
					}

					t = src[ip++];
					gtMatch = true;
				}
				else
				{
					if (!CopyLiterals(src, ref ip, dest, ref op, t, out error))
					{
						bytesWritten = op;
						return false;
					}

					gtFirstLiteralRun = true;
				}
			}

			while (true)
			{
				if (gtMatch)
				{
					gtMatch = false;
					goto match;
				}

				if (gtFirstLiteralRun)
				{
					gtFirstLiteralRun = false;
					goto first_literal_run;
				}

				if (ip >= src.Length)
				{
					bytesWritten = op;
					error = "Truncated LZO1X stream (missing EOF marker).";
					return false;
				}

				t = src[ip++];
				if (t >= 16)
					goto match;

				if (t == 0)
				{
					while (ip < src.Length && src[ip] == 0)
					{
						t += 255;
						ip++;
						if (t > dest.Length)
						{
							bytesWritten = op;
							error = "LZO1X literal run length overflow.";
							return false;
						}
					}

					if (ip >= src.Length)
					{
						bytesWritten = op;
						error = "Truncated LZO1X literal run length.";
						return false;
					}

					t += 15 + src[ip++];
				}

				if (!CopyLiterals(src, ref ip, dest, ref op, t + 3, out error))
				{
					bytesWritten = op;
					return false;
				}

			first_literal_run:
				if (ip >= src.Length)
				{
					bytesWritten = op;
					error = "Truncated LZO1X stream at first_literal_run.";
					return false;
				}

				t = src[ip++];
				if (t >= 16)
					goto match;

				if (ip >= src.Length)
				{
					bytesWritten = op;
					error = "Truncated LZO1X M2_MAX_OFFSET match.";
					return false;
				}

				mPos = op - (1 + 0x0800) - (t >> 2) - (src[ip++] << 2);
				if (!CopyMatchBytes(dest, ref op, mPos, 3, out error))
				{
					bytesWritten = op;
					return false;
				}

				gtMatchDone = true;

			match:
				do
				{
					if (gtMatchDone)
					{
						gtMatchDone = false;
						goto match_done;
					}

					int matchLen;
					if (t >= 64)
					{
						if (ip >= src.Length)
						{
							bytesWritten = op;
							error = "Truncated LZO1X M2 match.";
							return false;
						}

						mPos = op - 1 - ((t >> 2) & 7) - (src[ip++] << 3);
						matchLen = (t >> 5) + 1;
						if (!CopyMatchBytes(dest, ref op, mPos, matchLen, out error))
						{
							bytesWritten = op;
							return false;
						}

						goto match_done;
					}

					if (t >= 32)
					{
						t &= 31;
						if (t == 0)
						{
							while (ip < src.Length && src[ip] == 0)
							{
								t += 255;
								ip++;
								if (t > dest.Length)
								{
									bytesWritten = op;
									error = "LZO1X M3 length overflow.";
									return false;
								}
							}

							if (ip >= src.Length)
							{
								bytesWritten = op;
								error = "Truncated LZO1X M3 match length.";
								return false;
							}

							t += 31 + src[ip++];
						}

						if (ip + 2 > src.Length)
						{
							bytesWritten = op;
							error = "Truncated LZO1X M3 offset.";
							return false;
						}

						mPos = op - 1 - (BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(ip, 2)) >> 2);
						ip += 2;
						matchLen = t + 2;
					}
					else if (t >= 16)
					{
						mPos = op - ((t & 8) << 11);
						t &= 7;
						if (t == 0)
						{
							while (ip < src.Length && src[ip] == 0)
							{
								t += 255;
								ip++;
								if (t > dest.Length)
								{
									bytesWritten = op;
									error = "LZO1X M4 length overflow.";
									return false;
								}
							}

							if (ip >= src.Length)
							{
								bytesWritten = op;
								error = "Truncated LZO1X M4 match length.";
								return false;
							}

							t += 7 + src[ip++];
						}

						if (ip + 2 > src.Length)
						{
							bytesWritten = op;
							error = "Truncated LZO1X M4 offset.";
							return false;
						}

						mPos -= BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(ip, 2)) >> 2;
						ip += 2;
						if (mPos == op)
						{
							bytesWritten = op;
							return true;
						}

						mPos -= 0x4000;
						matchLen = t + 2;
					}
					else
					{
						if (ip >= src.Length)
						{
							bytesWritten = op;
							error = "Truncated LZO1X M1 match.";
							return false;
						}

						mPos = op - 1 - (t >> 2) - (src[ip++] << 2);
						if (!CopyMatchBytes(dest, ref op, mPos, 2, out error))
						{
							bytesWritten = op;
							return false;
						}

						goto match_done;
					}

					if (!CopyMatchBytes(dest, ref op, mPos, matchLen, out error))
					{
						bytesWritten = op;
						return false;
					}

				match_done:
					t = src[ip - 2] & 3;
					if (t == 0)
						break;

					if (!CopyLiterals(src, ref ip, dest, ref op, t, out error))
					{
						bytesWritten = op;
						return false;
					}

					if (ip >= src.Length)
					{
						bytesWritten = op;
						error = "Truncated LZO1X stream after trailing literals.";
						return false;
					}

					t = src[ip++];
				}
				while (true);
			}
		}

		static bool CopyLiterals(ReadOnlySpan<byte> src, ref int ip, Span<byte> dest, ref int op, int count, out string error)
		{
			error = null;
			if (ip + count > src.Length)
			{
				var avail = Math.Max(0, Math.Min(src.Length - ip, dest.Length - op));
				if (avail > 0)
				{
					src.Slice(ip, avail).CopyTo(dest.Slice(op, avail));
					op += avail;
				}

				error = "Truncated LZO1X literal bytes.";
				return false;
			}

			if (op + count > dest.Length)
			{
				var avail = Math.Max(0, dest.Length - op);
				if (avail > 0)
				{
					src.Slice(ip, avail).CopyTo(dest.Slice(op, avail));
					op += avail;
				}

				error = "LZO1X literal bytes exceeded destination buffer.";
				return false;
			}

			src.Slice(ip, count).CopyTo(dest.Slice(op, count));
			ip += count;
			op += count;
			return true;
		}

		static bool CopyMatchBytes(Span<byte> dest, ref int op, int mPos, int count, out string error)
		{
			error = null;
			if (mPos < 0 || mPos >= op)
			{
				error = $"Invalid LZO1X match offset {mPos} at output {op}.";
				return false;
			}

			var safeCount = Math.Min(count, dest.Length - op);
			for (var i = 0; i < safeCount; i++)
				dest[op + i] = dest[mPos + i];

			op += safeCount;
			if (safeCount < count)
			{
				error = "LZO1X match exceeded destination buffer.";
				return false;
			}

			return true;
		}

		static byte[] DecodeBase64Entries(MprIniSection section, string label, Action<string> logWarning)
		{
			var totalChars = 0;
			foreach (var entry in section.Entries)
				totalChars += entry.Value.Length;

			if (totalChars == 0)
				return Array.Empty<byte>();

			var sb = new StringBuilder(totalChars + 4);
			var hadInvalidChars = false;
			foreach (var entry in section.Entries)
			{
				foreach (var ch in entry.Value)
				{
					if (char.IsWhiteSpace(ch))
						continue;

					if (IsValidBase64Char(ch))
						sb.Append(ch);
					else
						hadInvalidChars = true;
				}
			}

			if (hadInvalidChars)
				logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}]: stripped invalid non-Base64 characters.");

			if (sb.Length == 0)
				return Array.Empty<byte>();

			var rem = sb.Length % 4;
			if (rem == 1)
			{
				logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}]: truncated Base64 stream (length % 4 == 1), trimming last character.");
				sb.Length -= 1;
			}
			else if (rem > 1)
			{
				logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}]: unpadded Base64 stream, appending {4 - rem} '=' padding character(s).");
				sb.Append('=', 4 - rem);
			}

			try
			{
				return Convert.FromBase64String(sb.ToString());
			}
			catch (FormatException ex)
			{
				// Salvage valid 4-char blocks up to the corruption point.
				var validQuadEnd = 0;
				var text = sb.ToString();
				var buf = new byte[3];
				for (var i = 0; i + 4 <= text.Length; i += 4)
				{
					if (!Convert.TryFromBase64Chars(text.AsSpan(i, 4), buf, out _))
						break;
					validQuadEnd = i + 4;
				}

				logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}]: corrupt Base64 data ({ex.Message}), salvaged {validQuadEnd}/{text.Length} chars.");
				return validQuadEnd > 0 ? Convert.FromBase64String(text[..validQuadEnd]) : Array.Empty<byte>();
			}
		}

		static bool IsValidBase64Char(char ch) =>
			(ch >= 'A' && ch <= 'Z') ||
			(ch >= 'a' && ch <= 'z') ||
			(ch >= '0' && ch <= '9') ||
			ch == '+' || ch == '/' || ch == '=';
	}
}
