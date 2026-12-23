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

using OpenRA;
using OpenRA.FileFormats;
using OpenRA.Graphics;
using OpenRA.Mods.Cnc.FileSystem;
using OpenRA.Mods.Common.SpriteLoaders;

static class RetailSprites
{
    public static void Generate(string gameDir, string outputDir)
    {
        foreach (var archive in new[] { "ra2.mix", "ra2md.mix", "langmd.mix" })
            AssetPathHelper.ResolveCaseInsensitiveFile(gameDir, archive);

        var units = new[] { "cons", "gi", "ivan", "rock", "spy", "yuri" };
        var direct = new[]
        {
            ("ra2.mix", "conquer.mix", "dragon.shp", "bits/projectiles/dragon.shp"),
            ("ra2.mix", "conquer.mix", "progbarm.shp", "uibits/progbarm.shp"),
            ("ra2.mix", "conquer.mix", "explolb.shp", "bits/animations/explolb.shp"),
            ("ra2.mix", "conquer.mix", "wccloud1.shp", "bits/animations/wccloud1.shp"),
            ("ra2.mix", "conquer.mix", "wccloud2.shp", "bits/animations/wccloud2.shp"),
            ("ra2.mix", "conquer.mix", "wccloud3.shp", "bits/animations/wccloud3.shp"),
            ("ra2.mix", "conquer.mix", "wclbolt1.shp", "bits/animations/wclbolt1.shp"),
            ("ra2.mix", "conquer.mix", "wclbolt2.shp", "bits/animations/wclbolt2.shp"),
            ("ra2.mix", "conquer.mix", "wclbolt3.shp", "bits/animations/wclbolt3.shp"),
            ("ra2.mix", "local.mix", "voxels.vpl", "bits/voxels.vpl"),
            ("ra2.mix", "local.mix", "game.fnt", "uibits/yr-menu.fnt"),
            ("ra2.mix", "local.mix", "mtnk.vxl", "bits/mtnk.vxl"),
            ("ra2.mix", "local.mix", "mtnkbarl.vxl", "bits/mtnkbarl.vxl"),
            ("ra2.mix", "local.mix", "mtnktur.vxl", "bits/mtnktur.vxl"),
            ("ra2md.mix", "conqmd.mix", "yurix.shp", "bits/yurix.shp"),
            ("langmd.mix", "cameomd.mix", "yypricon.shp", "bits/cameos/yypricon.shp"),
        };

        var count = 0;
        using (var ra2 = OpenMix(gameDir, "ra2.mix", new[] { "conquer.mix", "cache.mix" }))
        using (var conquer = OpenChild(ra2, "conquer.mix", units.Select(u => u + ".shp").ToArray()))
        using (var cache = OpenChild(ra2, "cache.mix", new[] { "unittem.pal" }))
        {
            var palette = new ImmutablePalette(OpenMember(cache, "unittem.pal"), new[] { 0 }, new[] { 1 });
            var colors = Enumerable.Range(0, Palette.Size).Select(palette.GetColor).ToArray();
            var loader = new ShpTSLoader();
            foreach (var unit in units)
            {
                var name = unit + ".shp";
                using var source = OpenMember(conquer, name);
                if (!loader.TryParseSprite(source, name, out var frames, out _) || frames.Length == 0)
                    throw new InvalidDataException($"Could not read {name}.");

                const int columns = 16;
                var cellWidth = frames.Max(f => f.Size.Width) + 2;
                var cellHeight = frames.Max(f => f.Size.Height) + 2;
                var width = columns * cellWidth;
                var height = ((frames.Length + columns - 1) / columns) * cellHeight;
                var pixels = new byte[width * height];
                var metadata = new Dictionary<string, string>(frames.Length);
                for (var i = 0; i < frames.Length; ++i)
                {
                    var frame = frames[i];
                    var x = i % columns * cellWidth + 1;
                    var y = i / columns * cellHeight + 1;
                    var fw = frame.Size.Width;
                    var fh = frame.Size.Height;
                    metadata.Add($"Frame[{i}]", FormattableString.Invariant($"{x},{y},{fw},{fh};{frame.Offset.X},{frame.Offset.Y}"));
                    if (frame.Data == null)
                        continue;

                    for (var row = 0; row < fh; ++row)
                        Buffer.BlockCopy(frame.Data, row * fw, pixels, (y + row) * width + x, fw);
                }

                WriteOut(outputDir, $"bits/{unit}-native.png", new Png(pixels, SpriteFrameType.Indexed8, width, height, colors, metadata).Save());
                count++;
            }
        }

        foreach (var outerGroup in direct.GroupBy(d => d.Item1))
        {
            var innerNames = outerGroup.Select(d => d.Item2).Distinct().ToArray();
            using var outer = OpenMix(gameDir, outerGroup.Key, innerNames);
            foreach (var innerGroup in outerGroup.GroupBy(d => d.Item2))
            {
                var memberNames = innerGroup.Select(d => d.Item3).Distinct().ToArray();
                using var inner = OpenChild(outer, innerGroup.Key, memberNames);
                foreach (var (_, _, memberName, relPath) in innerGroup)
                {
                    using var input = OpenMember(inner, memberName);
                    using var ms = new MemoryStream();
                    input.CopyTo(ms);
                    WriteOut(outputDir, relPath, ms.ToArray());
                    count++;
                }
            }
        }

        Console.WriteLine($"[Sprites] Generated {count} EA sprite/palette/font/vxl files.");
    }

    static void WriteOut(string root, string relativePath, byte[] bytes)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    static MixLoader.MixFile OpenMix(string dir, string name, string[] members) =>
        new(AssetPathHelper.OpenReadCaseInsensitive(dir, name), name, members);

    static MixLoader.MixFile OpenChild(MixLoader.MixFile parent, string name, string[] members) =>
        new(OpenMember(parent, name), name, members);

    static Stream OpenMember(MixLoader.MixFile parent, string name) =>
        parent.GetStream(name) ?? throw new FileNotFoundException($"{parent.Name} is missing {name}.");
}
