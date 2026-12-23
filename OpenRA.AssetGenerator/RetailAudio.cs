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
using System.Security.Cryptography;
using OpenRA.Mods.Cnc.FileFormats;
using OpenRA.Mods.Cnc.FileSystem;
using OpenRA.Mods.Common.FileFormats;

static class RetailAudio
{
    public static void Generate(string gameDir, string outputDir)
    {
        var audioDir = Path.Combine(outputDir, "audio");
        Directory.CreateDirectory(audioDir);

        using var language = new MixLoader.MixFile(AssetPathHelper.OpenReadCaseInsensitive(gameDir, "language.mix"), "language.mix", new[] { "audio.mix" });
        using var audio = new MixLoader.MixFile(Member(language, "audio.mix"), "audio.mix", new[] { "audio.bag", "audio.idx" });
        using var indexFile = Member(audio, "audio.idx");
        using var bagFile = Member(audio, "audio.bag");
        var index = new IdxReader(indexFile).Entries.ToDictionary(entry => entry.Filename, StringComparer.OrdinalIgnoreCase);

        var text = ReadSound("utext.wav", 6, "a4293dd10476a556bbac45b1df42a8fc0ec0c0d2b3cedd430e0264aeb13dcb67");
        WriteWave(Path.Combine(audioDir, "utext.wav"), text.Data, text.Entry.SampleRate);

        var siren = ReadSound("snuksire.wav", 12, "06f59fb144669bf0e8e6279deccbbf3cff4ed40037efab33d2aaa5744fc8c9f7");
        if (siren.Entry.ChunkSize != 512)
            throw new InvalidDataException("Unexpected siren IMA block length.");

        using var pcm = new MemoryStream();
        using (var writer = new BinaryWriter(pcm, System.Text.Encoding.ASCII, true))
        {
            for (var offset = 0; offset < siren.Data.Length; offset += 512)
            {
                var block = siren.Data.AsSpan(offset, Math.Min(512, siren.Data.Length - offset));
                if (block.Length < 4 || block[2] > 88 || block[3] != 0)
                    throw new InvalidDataException("Invalid siren IMA block.");

                var predictor = (int)BinaryPrimitives.ReadInt16LittleEndian(block);
                var step = (int)block[2];
                writer.Write((short)predictor);
                writer.Write(ImaAdpcmReader.LoadImaAdpcmSound(block[4..].ToArray(), ref step, ref predictor));
            }
        }

        WriteWave(Path.Combine(audioDir, "nuke-siren.wav"), pcm.ToArray(), siren.Entry.SampleRate);

        var tauntsDir = AssetPathHelper.ResolveCaseInsensitiveDirectory(gameDir, "Taunts");

        using (var zipFile = File.Create(Path.Combine(audioDir, "ra2-taunts.zip")))
        using (var zip = new ZipArchive(zipFile, ZipArchiveMode.Create))
        {
            var stockFiles = Directory.EnumerateFiles(tauntsDir)
                .ToDictionary(path => Path.GetFileName(path)!, StringComparer.OrdinalIgnoreCase);
            foreach (var country in new[] { "am", "ko", "fr", "ge", "br", "li", "ir", "cu", "ru" })
                for (var number = 1; number <= 8; ++number)
                {
                    var file = FormattableString.Invariant($"tau{country}{number:00}.wav");
                    if (!stockFiles.TryGetValue(file, out var sourcePath))
                        throw new FileNotFoundException($"Missing taunt audio file {file} in Taunts.");

                    var entry = zip.CreateEntry(file, CompressionLevel.SmallestSize);
                    entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    entry.ExternalAttributes = 0x01800000;
                    using var original = File.OpenRead(sourcePath);
                    using var copied = entry.Open();
                    original.CopyTo(copied);
                }
        }

        Console.WriteLine("[Audio] Generated utext.wav, nuke-siren.wav, and ra2-taunts.zip (72 taunts).");

        (IdxEntry Entry, byte[] Data) ReadSound(string name, uint flags, string expectedSha256)
        {
            var entry = index[name];
            if (entry.Flags != flags || entry.SampleRate != 22050 || entry.Length == 0 ||
                entry.Length > 1024 * 1024 || (long)entry.Offset + entry.Length > bagFile.Length)
                throw new InvalidDataException($"Unexpected original audio index for {name}.");

            bagFile.Position = entry.Offset;
            using var reader = new BinaryReader(bagFile, System.Text.Encoding.ASCII, true);
            var data = reader.ReadBytes(checked((int)entry.Length));
            if (data.Length != entry.Length ||
                !Convert.ToHexString(SHA256.HashData(data)).Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unexpected original audio bytes for {name}.");

            return (entry, data);
        }

        static void WriteWave(string path, byte[] data, uint rate)
        {
            using var writer = new BinaryWriter(File.Create(path));
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + data.Length);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(rate);
            writer.Write(rate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            writer.Write(data.Length);
            writer.Write(data);
        }

        static Stream Member(MixLoader.MixFile mix, string name) =>
            mix.GetStream(name) ?? throw new FileNotFoundException($"{mix.Name} is missing {name}.");
    }
}
