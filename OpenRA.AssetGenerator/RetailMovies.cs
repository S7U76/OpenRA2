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
using System.IO.Compression;
using System.Text;
using OpenRA.FileFormats;
using OpenRA.Graphics;
using OpenRA.Mods.Cnc.FileSystem;
using OpenRA.Mods.RA2.FileFormats.Bink;

static class RetailMovies
{
    public static void Generate(string gameDir, string outputDir)
    {
        var uiDir = Path.Combine(outputDir, "uibits");
        Directory.CreateDirectory(uiDir);

        // Main menu television loop from language.mix -> ra2ts_l.bik
        using (var tvBik = ReadRequired(AssetPathHelper.ResolveCaseInsensitiveFile(gameDir, "language.mix"), "ra2ts_l.bik"))
        {
            var tvFirstFrame = EncodeRa2Movie(tvBik, "ra2ts_l.bik", Path.Combine(uiDir, "ra2-mainmenu-tv.bin"), 632, 570, 431, 15);
            WriteMenuTvPng(tvFirstFrame, 632, 570, Path.Combine(uiDir, "ra2-menu-tv.png"));
        }

        // Westwood intro movie + audio from MOVIES01.MIX (or MOVIES02.MIX) -> westlogo.bik
        var moviesMix = FindMixContaining(gameDir, new[] { "MOVIES01.MIX", "MOVIES02.MIX" }, "westlogo.bik")
            ?? throw new FileNotFoundException("The selected game folder is missing westlogo.bik inside MOVIES01.MIX or MOVIES02.MIX.");
        using (var wwBik = ReadRequired(moviesMix, "westlogo.bik"))
            EncodeRa2Movie(wwBik, "westlogo.bik", Path.Combine(uiDir, "ra2-westwood.bin"), 640, 480, 129, 15, Path.Combine(uiDir, "ra2-westwood.wav"));

        // Yuri's Revenge main menu TV loop + EA/Westwood intro movie from langmd.mix
        var yrUiDir = Path.Combine(outputDir, "yr", "uibits");
        Directory.CreateDirectory(yrUiDir);
        var langMdMix = AssetPathHelper.ResolveCaseInsensitiveFile(gameDir, "langmd.mix");
        using (var yrTvBik = ReadRequired(langMdMix, "ra2ts_l.bik"))
        {
            var yrTvFirstFrame = EncodeRa2Movie(yrTvBik, "ra2ts_l.bik", Path.Combine(yrUiDir, "ra2-mainmenu-tv.bin"), 632, 570, 431, 15);
            WriteMenuTvPng(yrTvFirstFrame, 632, 570, Path.Combine(yrUiDir, "ra2-menu-tv.png"));
        }

        using (var yrWwBik = ReadRequired(langMdMix, "ea_wwlogo.bik"))
            EncodeRa2Movie(yrWwBik, "ea_wwlogo.bik", Path.Combine(yrUiDir, "ra2-westwood.bin"), 800, 600, 190, 15, Path.Combine(yrUiDir, "ra2-westwood.wav"));

        Console.WriteLine("[Movies] Generated RA2 and YR main-menu TV and Westwood intro videos/audio (built-in Bink decoder).");
    }

    static string? FindMixContaining(string gameDir, string[] candidates, string memberName)
    {
        foreach (var file in candidates)
        {
            var path = AssetPathHelper.TryResolveCaseInsensitiveFile(gameDir, file);
            if (path == null)
                continue;
            using var mix = new MixLoader.MixFile(File.OpenRead(path), Path.GetFileName(path), new[] { memberName });
            using var stream = mix.GetStream(memberName);
            if (stream != null && stream.Length > 0)
                return path;
        }

        return null;
    }

    static MemoryStream ReadRequired(string mixPath, string memberName)
    {
        if (!File.Exists(mixPath))
            throw new FileNotFoundException($"The selected game folder is missing {Path.GetFileName(mixPath)}.");
        using var mix = new MixLoader.MixFile(File.OpenRead(mixPath), Path.GetFileName(mixPath), new[] { memberName });
        using var stream = mix.GetStream(memberName)
            ?? throw new FileNotFoundException($"{Path.GetFileName(mixPath)} is missing {memberName}.");
        var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        return buffer;
    }

    static byte[] EncodeRa2Movie(
        Stream bikStream,
        string bikName,
        string destPath,
        int expectedWidth,
        int expectedHeight,
        int expectedFrames,
        int expectedFps,
        string? wavDestPath = null)
    {
        var header = new byte[36];
        bikStream.Position = 0;
        if (bikStream.Read(header, 0, 36) != 36)
            throw new InvalidDataException($"Truncated BIK header in {bikName}.");

        var frames = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8, 4));
        var width = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20, 4));
        var height = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(24, 4));
        var fps = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(28, 4));
        var divisor = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(32, 4));
        if (width != expectedWidth || height != expectedHeight || frames != expectedFrames || fps != expectedFps || divisor != 1)
            throw new InvalidDataException($"Unexpected BIK dimensions in {bikName}: {width}x{height} {frames}f @{fps}/{divisor}fps.");

        bikStream.Position = 0;
        var video = new BinkVideo(bikStream, useFramePadding: false);
        if (video.Width != expectedWidth || video.Height != expectedHeight || video.FrameCount != expectedFrames)
            throw new InvalidDataException($"Unexpected decoded BIK parameters in {bikName}: {video.Width}x{video.Height} {video.FrameCount}f.");

        var frameBytes = width * height * 4;
        var previous = new byte[frameBytes];
        var delta = new byte[frameBytes];
        var firstFrame = new byte[frameBytes];

        using (var outStream = File.Create(destPath))
        {
            var magic = new byte[12];
            magic[0] = (byte)'R';
            magic[1] = (byte)'A';
            magic[2] = (byte)'2';
            magic[3] = (byte)'M';
            BinaryPrimitives.WriteUInt16LittleEndian(magic.AsSpan(4, 2), (ushort)width);
            BinaryPrimitives.WriteUInt16LittleEndian(magic.AsSpan(6, 2), (ushort)height);
            BinaryPrimitives.WriteUInt16LittleEndian(magic.AsSpan(8, 2), (ushort)frames);
            BinaryPrimitives.WriteUInt16LittleEndian(magic.AsSpan(10, 2), (ushort)fps);
            outStream.Write(magic);

            using var zlib = new ZLibStream(outStream, CompressionLevel.Optimal, leaveOpen: true);
            for (var i = 0; i < frames; ++i)
            {
                if (i > 0)
                    video.AdvanceFrame();

                var current = video.CurrentFrameData;
                if (i == 0)
                    Buffer.BlockCopy(current, 0, firstFrame, 0, frameBytes);

                for (var b = 0; b < frameBytes; ++b)
                    delta[b] = (byte)(current[b] ^ previous[b]);

                zlib.Write(delta, 0, frameBytes);
                Buffer.BlockCopy(current, 0, previous, 0, frameBytes);
            }
        }

        if (wavDestPath != null)
        {
            if (!video.HasAudio || video.AudioData.Length == 0 || video.AudioChannels <= 0 || video.SampleRate <= 0 || video.SampleBits != 16)
                throw new InvalidDataException($"Failed to decode 16-bit PCM audio track from {bikName}.");

            WriteWave(wavDestPath, video.AudioData, video.AudioChannels, video.SampleRate, video.SampleBits);
        }

        return firstFrame;
    }

    static void WriteMenuTvPng(byte[] bgra, int width, int height, string destPath)
    {
        var rgba = new byte[1024 * 1024 * 4];
        for (var y = 0; y < height; ++y)
            for (var x = 0; x < width; ++x)
            {
                var src = (y * width + x) * 4;
                var dst = (y * 1024 + x) * 4;
                rgba[dst] = bgra[src + 2];
                rgba[dst + 1] = bgra[src + 1];
                rgba[dst + 2] = bgra[src];
                rgba[dst + 3] = 255;
            }

        for (var y = height; y < 600; ++y)
            for (var x = 0; x < width; ++x)
                rgba[(y * 1024 + x) * 4 + 3] = 255;

        File.WriteAllBytes(destPath, new Png(rgba, SpriteFrameType.Rgba32, 1024, 1024).Save());
    }

    static void WriteWave(string destPath, byte[] pcmData, int channels, int sampleRate, int sampleBits)
    {
        var blockAlign = (short)(channels * (sampleBits / 8));
        var byteRate = sampleRate * blockAlign;

        using var writer = new BinaryWriter(File.Create(destPath));
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + pcmData.Length);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)channels);
        writer.Write(sampleRate);
        writer.Write(byteRate);
        writer.Write(blockAlign);
        writer.Write((short)sampleBits);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(pcmData.Length);
        writer.Write(pcmData);
    }
}
