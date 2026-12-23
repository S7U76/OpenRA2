#region Copyright & License Information
/*
 * Copyright (c) 2026 Sami Saad (S7U76) - OpenRA2 Launcher
 * Source code is licensed under the GNU General Public License v3.0 (see LICENSE).
 * Launcher icon/branding assets (Assets/openra2-icon.*) are All Rights Reserved (see BRANDING.md).
 */
#endregion

using System.Runtime.InteropServices;
using System.Text;

namespace OpenRA.RA2Launcher;

/// <summary>
/// Decodes retail Red Alert 2 (theme.mix -> ra2-opt.wav) and Yuri's Revenge (thememd.mix -> optionx.wav)
/// main menu music directly into memory and plays them via winmm waveOut with smooth real-time crossfading
/// when hovering over each game panel.
/// </summary>
sealed class LauncherMusicPlayer : IDisposable
{
	public enum ActiveTheme
	{
		None,
		RedAlert2,
		YurisRevenge
	}

	const int SampleRate = 22050;
	const int Channels = 2;
	const int FramesPerBuffer = 1024; // ~46ms latency
	const int BufferCount = 3;
	const float MaxVolume = 0.80f;

	static readonly int[] ImaIndexAdjust = [-1, -1, -1, -1, 2, 4, 6, 8];
	static readonly int[] ImaStepTable =
	[
		7, 8, 9, 10, 11, 12, 13, 14, 16,
		17, 19, 21, 23, 25, 28, 31, 34, 37,
		41, 45, 50, 55, 60, 66, 73, 80, 88,
		97, 107, 118, 130, 143, 157, 173, 190, 209,
		230, 253, 279, 307, 337, 371, 408, 449, 494,
		544, 598, 658, 724, 796, 876, 963, 1060, 1166,
		1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749,
		3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484,
		7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289,
		16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
	];

	static readonly uint[] CrcTable = BuildCrcTable();

	volatile short[]? ra2Samples;
	volatile short[]? yrSamples;
	volatile ActiveTheme targetTheme = ActiveTheme.None;
	volatile bool enabled;
	volatile bool disposed;

	readonly object sfxLock = new();
	readonly List<(short[] Samples, int Pos)> activeSfx = new();

	volatile int lastOpenResult = -1;
	volatile int lastWriteResult = -1;
	volatile int buffersWritten;

	Thread? audioThread;

	public bool Enabled
	{
		get => enabled;
		set => enabled = value;
	}

	public bool HasRa2Track => ra2Samples != null;
	public bool HasYrTrack => yrSamples != null;
	public int LastOpenResult => lastOpenResult;
	public int LastWriteResult => lastWriteResult;
	public int BuffersWritten => buffersWritten;

	public LauncherMusicPlayer(string rootDir, bool enabled)
	{
		this.enabled = enabled;

		audioThread = new Thread(AudioLoop)
		{
			IsBackground = true,
			Name = "LauncherMusicMixer",
			Priority = ThreadPriority.AboveNormal
		};
		audioThread.Start();

		ReloadTracks(rootDir);
	}

	public void ReloadTracks(string rootDir)
	{
		Task.Run(() =>
		{
			if (disposed)
				return;

			var ra2 = LoadMenuTrack(rootDir, "ra2-menu.wav", "theme.mix", "ra2-opt.wav");
			var yr = LoadMenuTrack(rootDir, "yr-menu.wav", "thememd.mix", "optionx.wav");
			if (!disposed)
			{
				ra2Samples = ra2;
				yrSamples = yr;
			}
		});
	}

	public void PlayOneShot(short[] pcm)
	{
		if (disposed || !enabled || pcm.Length < 2)
			return;

		lock (sfxLock)
		{
			if (activeSfx.Count >= 6)
				activeSfx.RemoveAt(0);
			activeSfx.Add((pcm, 0));
		}
	}

	public void SetHoverTheme(ActiveTheme theme)
	{
		targetTheme = theme;
	}

	public void Dispose()
	{
		disposed = true;
		targetTheme = ActiveTheme.None;
		try
		{
			audioThread?.Join(400);
		}
		catch
		{
			// Ignore shutdown race.
		}
	}

	void AudioLoop()
	{
		if (OperatingSystem.IsWindows())
			RunWinMmAudioLoop();
		else
			RunSdl2AudioLoop();
	}

	void RunWinMmAudioLoop()
	{
		var fmt = new WaveFormatEx
		{
			wFormatTag = 1, // PCM
			nChannels = Channels,
			nSamplesPerSec = SampleRate,
			wBitsPerSample = 16,
			nBlockAlign = Channels * 2,
			nAvgBytesPerSec = SampleRate * Channels * 2,
			cbSize = 0
		};

		var openRes = waveOutOpen(out var hWaveOut, -1, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
		lastOpenResult = openRes;
		if (openRes != 0 || hWaveOut == IntPtr.Zero)
			return;

		var hdrSize = Marshal.SizeOf<WaveHdr>();
		var flagsOffset = Marshal.OffsetOf<WaveHdr>(nameof(WaveHdr.dwFlags)).ToInt32();
		var bytesPerBuf = FramesPerBuffer * Channels * sizeof(short);

		var buffers = new short[BufferCount][];
		var dataPins = new GCHandle[BufferCount];
		var hdrPtrs = new IntPtr[BufferCount];

		try
		{
			for (var i = 0; i < BufferCount; i++)
			{
				buffers[i] = new short[FramesPerBuffer * Channels];
				dataPins[i] = GCHandle.Alloc(buffers[i], GCHandleType.Pinned);
				hdrPtrs[i] = Marshal.AllocHGlobal(hdrSize);

				var hdr = new WaveHdr
				{
					lpData = dataPins[i].AddrOfPinnedObject(),
					dwBufferLength = bytesPerBuf,
					dwFlags = 0
				};
				Marshal.StructureToPtr(hdr, hdrPtrs[i], false);

				// Prepare once and NEVER overwrite the WaveHdr struct afterwards (preserves WHDR_PREPARED).
				var prepRes = waveOutPrepareHeader(hWaveOut, hdrPtrs[i], hdrSize);
				if (prepRes != 0)
				{
					lastWriteResult = prepRes;
					return;
				}
			}

			var ra2Pos = 0;
			var yrPos = 0;
			var ra2Gain = 0f;
			var yrGain = 0f;
			const float fadePerSample = 1f / (SampleRate * 0.28f); // ~280ms crisp smooth crossfade

			// Queue initial rolling buffers
			for (var i = 0; i < BufferCount; i++)
			{
				FillMixBuffer(buffers[i], ref ra2Pos, ref yrPos, ref ra2Gain, ref yrGain, fadePerSample);
				var wr = waveOutWrite(hWaveOut, hdrPtrs[i], hdrSize);
				lastWriteResult = wr;
				if (wr == 0)
					buffersWritten++;
			}

			var nextBuf = 0;
			while (!disposed)
			{
				var flags = (uint)Marshal.ReadInt32(hdrPtrs[nextBuf], flagsOffset);
				if ((flags & WHDR_DONE) == 0)
				{
					Thread.Sleep(8);
					continue;
				}

				FillMixBuffer(buffers[nextBuf], ref ra2Pos, ref yrPos, ref ra2Gain, ref yrGain, fadePerSample);
				var wr = waveOutWrite(hWaveOut, hdrPtrs[nextBuf], hdrSize);
				lastWriteResult = wr;
				if (wr == 0)
					buffersWritten++;
				nextBuf = (nextBuf + 1) % BufferCount;
			}
		}
		catch
		{
			// Never crash launcher on audio device changes.
		}
		finally
		{
			try
			{
				waveOutReset(hWaveOut);
				for (var i = 0; i < BufferCount; i++)
				{
					if (hdrPtrs[i] != IntPtr.Zero)
					{
						waveOutUnprepareHeader(hWaveOut, hdrPtrs[i], hdrSize);
						Marshal.FreeHGlobal(hdrPtrs[i]);
					}

					if (dataPins[i].IsAllocated)
						dataPins[i].Free();
				}

				waveOutClose(hWaveOut);
			}
			catch
			{
				// Ignore cleanup errors.
			}
		}
	}

	void RunSdl2AudioLoop()
	{
		var sdl = TryLoadSdl2();
		if (sdl == IntPtr.Zero)
			return;

		try
		{
			var initSubSystem = Marshal.GetDelegateForFunctionPointer<SdlInitSubSystemDelegate>(NativeLibrary.GetExport(sdl, "SDL_InitSubSystem"));
			var openDevice = Marshal.GetDelegateForFunctionPointer<SdlOpenAudioDeviceDelegate>(NativeLibrary.GetExport(sdl, "SDL_OpenAudioDevice"));
			var pauseDevice = Marshal.GetDelegateForFunctionPointer<SdlPauseAudioDeviceDelegate>(NativeLibrary.GetExport(sdl, "SDL_PauseAudioDevice"));
			var queueAudio = Marshal.GetDelegateForFunctionPointer<SdlQueueAudioDelegate>(NativeLibrary.GetExport(sdl, "SDL_QueueAudio"));
			var getQueuedSize = Marshal.GetDelegateForFunctionPointer<SdlGetQueuedAudioSizeDelegate>(NativeLibrary.GetExport(sdl, "SDL_GetQueuedAudioSize"));
			var closeDevice = Marshal.GetDelegateForFunctionPointer<SdlCloseAudioDeviceDelegate>(NativeLibrary.GetExport(sdl, "SDL_CloseAudioDevice"));

			if (initSubSystem(SDL_INIT_AUDIO) != 0)
				return;

			var desired = new SdlAudioSpec
			{
				Freq = SampleRate,
				Format = AUDIO_S16LSB,
				Channels = Channels,
				Samples = FramesPerBuffer
			};

			var deviceId = openDevice(IntPtr.Zero, 0, ref desired, out _, 0);
			lastOpenResult = deviceId == 0 ? -1 : 0;
			if (deviceId == 0)
				return;

			try
			{
				pauseDevice(deviceId, 0);

				var buffer = new short[FramesPerBuffer * Channels];
				var bytesPerBuf = (uint)(buffer.Length * sizeof(short));
				var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
				try
				{
					var ptr = pin.AddrOfPinnedObject();
					var ra2Pos = 0;
					var yrPos = 0;
					var ra2Gain = 0f;
					var yrGain = 0f;
					const float fadePerSample = 1f / (SampleRate * 0.28f);

					while (!disposed)
					{
						if (getQueuedSize(deviceId) >= bytesPerBuf * BufferCount)
						{
							Thread.Sleep(10);
							continue;
						}

						FillMixBuffer(buffer, ref ra2Pos, ref yrPos, ref ra2Gain, ref yrGain, fadePerSample);
						var qr = queueAudio(deviceId, ptr, bytesPerBuf);
						lastWriteResult = qr;
						if (qr == 0)
							buffersWritten++;
					}
				}
				finally
				{
					pin.Free();
				}
			}
			finally
			{
				closeDevice(deviceId);
			}
		}
		catch
		{
			// Graceful silent fallback when SDL2 audio is unavailable.
		}
	}

	static IntPtr TryLoadSdl2()
	{
		var names = OperatingSystem.IsMacOS()
			? new[]
			{
				Path.Combine(AppContext.BaseDirectory, "libSDL2.dylib"),
				Path.Combine(AppContext.BaseDirectory, "SDL2.dylib"),
				"libSDL2-2.0.0.dylib",
				"libSDL2.dylib",
				"/opt/homebrew/lib/libSDL2.dylib",
				"/usr/local/lib/libSDL2.dylib"
			}
			: new[]
			{
				Path.Combine(AppContext.BaseDirectory, "libSDL2-2.0.so.0"),
				"libSDL2-2.0.so.0",
				"libSDL2.so"
			};

		foreach (var name in names)
		{
			if (NativeLibrary.TryLoad(name, out var handle))
				return handle;
		}

		return IntPtr.Zero;
	}

	void FillMixBuffer(short[] dst, ref int ra2Pos, ref int yrPos, ref float ra2Gain, ref float yrGain, float fadeStep)
	{
		var ra2 = ra2Samples;
		var yr = yrSamples;
		var active = enabled ? targetTheme : ActiveTheme.None;
		var targetRa2 = (active == ActiveTheme.RedAlert2 && ra2 != null) ? MaxVolume : 0f;
		var targetYr = (active == ActiveTheme.YurisRevenge && yr != null) ? MaxVolume : 0f;

		bool hasSfx;
		lock (sfxLock)
			hasSfx = enabled && activeSfx.Count > 0;

		if (!hasSfx && ra2Gain <= 0.0001f && yrGain <= 0.0001f && targetRa2 == 0f && targetYr == 0f)
		{
			Array.Clear(dst);
			return;
		}

		for (var frame = 0; frame < FramesPerBuffer; frame++)
		{
			ra2Gain = MoveToward(ra2Gain, targetRa2, fadeStep);
			yrGain = MoveToward(yrGain, targetYr, fadeStep);

			var left = 0f;
			var right = 0f;

			if (ra2 != null && ra2Gain > 0.0001f)
			{
				left += ra2[ra2Pos] * ra2Gain;
				right += ra2[ra2Pos + 1] * ra2Gain;
				ra2Pos += 2;
				if (ra2Pos >= ra2.Length)
					ra2Pos = 0;
			}

			if (yr != null && yrGain > 0.0001f)
			{
				left += yr[yrPos] * yrGain;
				right += yr[yrPos + 1] * yrGain;
				yrPos += 2;
				if (yrPos >= yr.Length)
					yrPos = 0;
			}

			var idx = frame * 2;
			dst[idx] = (short)Math.Clamp((int)left, short.MinValue, short.MaxValue);
			dst[idx + 1] = (short)Math.Clamp((int)right, short.MinValue, short.MaxValue);
		}

		if (hasSfx)
		{
			lock (sfxLock)
			{
				for (var s = activeSfx.Count - 1; s >= 0; s--)
				{
					var (samples, pos) = activeSfx[s];
					var remaining = samples.Length - pos;
					var count = Math.Min(remaining, dst.Length);
					for (var i = 0; i < count; i++)
						dst[i] = (short)Math.Clamp(dst[i] + samples[pos + i], short.MinValue, short.MaxValue);

					pos += count;
					if (pos >= samples.Length)
						activeSfx.RemoveAt(s);
					else
						activeSfx[s] = (samples, pos);
				}
			}
		}
	}

	static float MoveToward(float current, float target, float maxDelta)
	{
		if (current < target)
			return Math.Min(target, current + maxDelta);
		if (current > target)
			return Math.Max(target, current - maxDelta);
		return current;
	}

	static short[]? LoadMenuTrack(string rootDir, string customWavName, string mixFileName, string innerWavName)
	{
		string[] directCandidates =
		[
			Path.Combine(rootDir, "OpenRA.RA2Launcher", "Assets", customWavName),
			Path.Combine(AppContext.BaseDirectory, "Assets", customWavName)
		];

		foreach (var path in directCandidates)
		{
			if (!File.Exists(path))
				continue;
			try
			{
				var decoded = DecodeWavToStereo22k(File.ReadAllBytes(path));
				if (decoded != null)
					return TrimLeadingSilence(decoded);
			}
			catch
			{
				// Fall through to MIX archives.
			}
		}

		var supportDir = Program.GetSupportDir(rootDir);
		var standaloneSupport = Program.GetDefaultStandaloneSupportDir();
		var mixDirs = new List<string>
		{
			Path.Combine(supportDir, "Content", "ra2"),
			Path.Combine(supportDir, "Content", "yr"),
			Path.Combine(standaloneSupport, "Content", "ra2"),
			Path.Combine(standaloneSupport, "Content", "yr"),
			Path.Combine(rootDir, "Content", "ra2"),
			Path.Combine(rootDir, "Content", "yr")
		};

		var configuredDir = LauncherSettings.Load(rootDir).ContentDirectory?.Trim();
		if (!string.IsNullOrEmpty(configuredDir))
			mixDirs.Add(configuredDir);

		var envContentDir = Environment.GetEnvironmentVariable("RA2_CONTENT_DIR")?.Trim();
		if (!string.IsNullOrEmpty(envContentDir))
			mixDirs.Add(envContentDir);

		foreach (var dir in mixDirs)
		{
			var mixPath = Program.ResolveCaseInsensitiveFile(dir, mixFileName);
			if (mixPath == null)
				continue;

			try
			{
				var rawWav = ExtractFromUnencryptedMix(mixPath, innerWavName);
				if (rawWav != null)
				{
					var decoded = DecodeWavToStereo22k(rawWav);
					if (decoded != null)
						return TrimLeadingSilence(decoded);
				}
			}
			catch
			{
				// Try next location.
			}
		}

		return null;
	}

	static short[] TrimLeadingSilence(short[] stereoPcm)
	{
		const int threshold = 220;
		var startIdx = 0;
		var maxScan = Math.Min(stereoPcm.Length - 2, SampleRate * 2 * 4); // Trim up to 4s of dead air
		while (startIdx < maxScan)
		{
			if (Math.Abs((int)stereoPcm[startIdx]) >= threshold || Math.Abs((int)stereoPcm[startIdx + 1]) >= threshold)
				break;
			startIdx += 2;
		}

		if (startIdx <= 0)
			return stereoPcm;

		var trimmed = new short[stereoPcm.Length - startIdx];
		Array.Copy(stereoPcm, startIdx, trimmed, 0, trimmed.Length);
		return trimmed;
	}

	static uint[] BuildCrcTable()
	{
		var table = new uint[256];
		for (uint i = 0; i < 256; i++)
		{
			var c = i;
			for (var k = 0; k < 8; k++)
				c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
			table[i] = c;
		}

		return table;
	}

	static uint ComputeCrc32(byte[] data)
	{
		var crc = 0xFFFFFFFFu;
		foreach (var b in data)
			crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
		return ~crc;
	}

	static uint ComputeMixId(string filename)
	{
		var upper = Encoding.ASCII.GetBytes(filename.ToUpperInvariant());
		var len = upper.Length;
		var remainder = len & 3;
		if (remainder == 0)
			return ComputeCrc32(upper);

		var aligned = len & ~3;
		var padded = new byte[aligned + 4];
		Buffer.BlockCopy(upper, 0, padded, 0, len);
		padded[len] = (byte)remainder;
		var padByte = padded[aligned];
		for (var i = len + 1; i < padded.Length; i++)
			padded[i] = padByte;

		return ComputeCrc32(padded);
	}

	static byte[]? ExtractFromUnencryptedMix(string mixPath, string innerFileName)
	{
		using var fs = File.OpenRead(mixPath);
		using var br = new BinaryReader(fs);
		if (fs.Length < 10)
			return null;

		var flags = br.ReadUInt32();
		int count;
		long dataOffset;
		if ((flags & 0xFFFF) == 0)
		{
			if ((flags & 0x00020000) != 0)
				return null;
			count = br.ReadUInt16();
			br.ReadUInt32();
			dataOffset = 10L + count * 12L;
		}
		else
		{
			fs.Position = 0;
			count = br.ReadUInt16();
			br.ReadUInt32();
			dataOffset = 6L + count * 12L;
		}

		var targetId = ComputeMixId(innerFileName);
		for (var i = 0; i < count; i++)
		{
			var id = br.ReadUInt32();
			var offset = br.ReadUInt32();
			var size = br.ReadUInt32();
			if (id == targetId)
			{
				fs.Position = dataOffset + offset;
				return br.ReadBytes((int)size);
			}
		}

		return null;
	}

	internal static short[]? DecodeWavToStereo22k(byte[] wavBytes)
	{
		using var ms = new MemoryStream(wavBytes, writable: false);
		using var br = new BinaryReader(ms);
		if (wavBytes.Length < 44)
			return null;

		var riff = Encoding.ASCII.GetString(br.ReadBytes(4));
		br.ReadInt32();
		var wave = Encoding.ASCII.GetString(br.ReadBytes(4));
		if (riff != "RIFF" || wave != "WAVE")
			return null;

		short formatTag = 0;
		short channels = 0;
		int sampleRate = 0;
		short blockAlign = 0;
		short bitsPerSample = 0;
		int dataOffset = -1;
		int dataSize = 0;

		while (ms.Position + 8 <= ms.Length)
		{
			if ((ms.Position & 1) == 1)
				ms.Position++;
			if (ms.Position + 8 > ms.Length)
				break;

			var chunkId = Encoding.ASCII.GetString(br.ReadBytes(4));
			var chunkSize = br.ReadInt32();
			if (chunkId == "fmt ")
			{
				formatTag = br.ReadInt16();
				channels = br.ReadInt16();
				sampleRate = br.ReadInt32();
				br.ReadInt32();
				blockAlign = br.ReadInt16();
				bitsPerSample = br.ReadInt16();
				if (chunkSize > 16)
					ms.Position += chunkSize - 16;
			}
			else if (chunkId == "data")
			{
				dataOffset = (int)ms.Position;
				dataSize = Math.Min(chunkSize, (int)(ms.Length - ms.Position));
				ms.Position += dataSize;
			}
			else
			{
				ms.Position += chunkSize;
			}
		}

		if (dataOffset < 0 || dataSize <= 0 || channels <= 0 || sampleRate <= 0)
			return null;

		short[]? pcm;
		if (formatTag == 1 && bitsPerSample == 16)
		{
			var count = dataSize / 2;
			pcm = new short[count];
			Buffer.BlockCopy(wavBytes, dataOffset, pcm, 0, count * 2);
		}
		else if (formatTag == 0x0011 && blockAlign > 0)
		{
			pcm = DecodeImaAdpcm(wavBytes, dataOffset, dataSize, blockAlign, channels);
		}
		else
		{
			return null;
		}

		if (pcm == null || pcm.Length == 0)
			return null;

		if (channels == 1)
		{
			var stereo = new short[pcm.Length * 2];
			for (var i = 0; i < pcm.Length; i++)
			{
				stereo[i * 2] = pcm[i];
				stereo[i * 2 + 1] = pcm[i];
			}

			pcm = stereo;
		}

		if (sampleRate != SampleRate)
			pcm = ResampleStereo(pcm, sampleRate, SampleRate);

		return pcm;
	}

	static short[] DecodeImaAdpcm(byte[] src, int dataOffset, int dataSize, int blockAlign, int channels)
	{
		var numBlocks = dataSize / blockAlign;
		var blockDataSize = blockAlign - channels * 4;
		var samplesPerBlockPerChannel = 1 + (blockDataSize / (channels * 4)) * 8;
		var output = new short[numBlocks * samplesPerBlockPerChannel * channels];
		var outIdx = 0;

		var predictor = new int[channels];
		var stepIndex = new int[channels];
		var chanSamples = new short[channels][];
		for (var c = 0; c < channels; c++)
			chanSamples[c] = new short[8];

		for (var b = 0; b < numBlocks; b++)
		{
			var pos = dataOffset + b * blockAlign;

			for (var c = 0; c < channels; c++)
			{
				predictor[c] = (short)(src[pos] | (src[pos + 1] << 8));
				stepIndex[c] = Math.Clamp((int)src[pos + 2], 0, 88);
				pos += 4;
				output[outIdx++] = (short)predictor[c];
			}

			var bytesRead = 0;
			while (bytesRead < blockDataSize)
			{
				for (var c = 0; c < channels; c++)
				{
					var idx = stepIndex[c];
					var pred = predictor[c];
					var buf = chanSamples[c];
					var s = 0;
					for (var k = 0; k < 4; k++)
					{
						var packed = src[pos++];
						buf[s++] = DecodeImaNibble((byte)(packed & 0x0F), ref idx, ref pred);
						buf[s++] = DecodeImaNibble((byte)(packed >> 4), ref idx, ref pred);
					}

					stepIndex[c] = idx;
					predictor[c] = pred;
					bytesRead += 4;
				}

				for (var s = 0; s < 8; s++)
				{
					for (var c = 0; c < channels; c++)
						output[outIdx++] = chanSamples[c][s];
				}
			}
		}

		return output;
	}

	static short DecodeImaNibble(byte nibble, ref int index, ref int current)
	{
		var sign = (nibble & 8) != 0;
		nibble &= 7;
		var step = ImaStepTable[index];
		var delta = (step * nibble) / 4 + step / 8;
		if (sign)
			delta = -delta;

		current = Math.Clamp(current + delta, short.MinValue, short.MaxValue);
		index = Math.Clamp(index + ImaIndexAdjust[nibble], 0, 88);
		return (short)current;
	}

	static short[] ResampleStereo(short[] src, int srcRate, int dstRate)
	{
		var srcFrames = src.Length / 2;
		var dstFrames = (int)((long)srcFrames * dstRate / srcRate);
		var dst = new short[dstFrames * 2];
		var ratio = (double)srcRate / dstRate;

		for (var i = 0; i < dstFrames; i++)
		{
			var pos = i * ratio;
			var i0 = Math.Min((int)pos, srcFrames - 1);
			var i1 = Math.Min(i0 + 1, srcFrames - 1);
			var frac = (float)(pos - i0);
			dst[i * 2] = (short)(src[i0 * 2] + (src[i1 * 2] - src[i0 * 2]) * frac);
			dst[i * 2 + 1] = (short)(src[i0 * 2 + 1] + (src[i1 * 2 + 1] - src[i0 * 2 + 1]) * frac);
		}

		return dst;
	}

	const uint WHDR_DONE = 0x00000001;

	[StructLayout(LayoutKind.Sequential)]
	struct WaveFormatEx
	{
		public ushort wFormatTag;
		public ushort nChannels;
		public uint nSamplesPerSec;
		public uint nAvgBytesPerSec;
		public ushort nBlockAlign;
		public ushort wBitsPerSample;
		public ushort cbSize;
	}

	[StructLayout(LayoutKind.Sequential)]
	struct WaveHdr
	{
		public IntPtr lpData;
		public int dwBufferLength;
		public int dwBytesRecorded;
		public IntPtr dwUser;
		public uint dwFlags;
		public uint dwLoops;
		public IntPtr lpNext;
		public IntPtr reserved;
	}

	[DllImport("winmm.dll")]
	static extern int waveOutOpen(out IntPtr hWaveOut, int uDeviceID, ref WaveFormatEx lpFormat, IntPtr dwCallback, IntPtr dwInstance, int dwFlags);

	[DllImport("winmm.dll")]
	static extern int waveOutPrepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);

	[DllImport("winmm.dll")]
	static extern int waveOutUnprepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);

	[DllImport("winmm.dll")]
	static extern int waveOutWrite(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);

	[DllImport("winmm.dll")]
	static extern int waveOutReset(IntPtr hWaveOut);

	const uint SDL_INIT_AUDIO = 0x00000010u;
	const ushort AUDIO_S16LSB = 0x8010;

	[StructLayout(LayoutKind.Sequential)]
	struct SdlAudioSpec
	{
		public int Freq;
		public ushort Format;
		public byte Channels;
		public byte Silence;
		public ushort Samples;
		public ushort Padding;
		public uint Size;
		public IntPtr Callback;
		public IntPtr Userdata;
	}

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	delegate int SdlInitSubSystemDelegate(uint flags);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	delegate uint SdlOpenAudioDeviceDelegate(IntPtr device, int isCapture, ref SdlAudioSpec desired, out SdlAudioSpec obtained, int allowedChanges);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	delegate void SdlPauseAudioDeviceDelegate(uint dev, int pauseOn);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	delegate int SdlQueueAudioDelegate(uint dev, IntPtr data, uint len);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	delegate uint SdlGetQueuedAudioSizeDelegate(uint dev);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	delegate void SdlCloseAudioDeviceDelegate(uint dev);

	[DllImport("winmm.dll")]
	static extern int waveOutClose(IntPtr hWaveOut);
}
