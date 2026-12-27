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
using OpenRA;
using OpenRA.FileFormats;
using OpenRA.Graphics;
using OpenRA.Mods.Cnc.FileSystem;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Primitives;

static class RetailVoxels
{
    sealed record LoadedModel(Ra2VxlFile Vxl, Ra2HvaFile? Hva);
    sealed record UnitSpec(string OutputPath, string[] Models, int CellSize, int Facings, bool Shadows);

    static readonly UnitSpec[] Units =
    {
        new("bits/amcvhull.png", new[] { "mcv" }, 128, 128, true),
        new("bits/smcvhull.png", new[] { "smcv" }, 120, 128, true),
        new("bits/apochull.png", new[] { "mtnk" }, 100, 128, true),
        new("bits/apocturret.png", new[] { "mtnktur", "mtnkbarl" }, 100, 128, false),
        new("bits/mtnkhull.png", new[] { "gtnk" }, 92, 128, true),
        new("bits/mtnkturret.png", new[] { "gtnktur", "gtnkbarl" }, 92, 128, false),
        new("bits/htnkhull.png", new[] { "htnk" }, 92, 128, true),
        new("bits/htnkturret.png", new[] { "htnktur", "htnkbarl" }, 92, 128, false),
        new("bits/htkhull.png", new[] { "htk" }, 120, 128, true),
        new("bits/htkturret.png", new[] { "htktur", "htkbarl" }, 120, 128, false),
        new("bits/fvhull.png", new[] { "fv" }, 120, 128, true),
        new("bits/fvturret-missile.png", new[] { "fvtur" }, 120, 128, false),
        new("bits/fvturret-mg.png", new[] { "fvtur1" }, 120, 128, false),
        new("bits/fvturret-repair.png", new[] { "fvtur2" }, 120, 128, false),
        new("bits/fvturret-hitech.png", new[] { "fvtur3" }, 120, 128, false),
        new("bits/harvhull.png", new[] { "harv" }, 128, 128, false),
        new("bits/harvturret.png", new[] { "harvtur" }, 128, 128, false),
        new("bits/horvhull.png", new[] { "horv" }, 128, 128, false),
        new("bits/cminhull.png", new[] { "cmin" }, 120, 128, false),
        new("bits/cmonhull.png", new[] { "cmon" }, 120, 128, false),
        new("bits/mgtkhull.png", new[] { "rtnk" }, 100, 128, true),
        new("bits/tnkdhull.png", new[] { "tnkd" }, 108, 128, true),
        new("bits/ttnkhull.png", new[] { "ttnk" }, 88, 128, true),
        new("bits/ttnkturret.png", new[] { "ttnktur" }, 88, 128, false),
        new("bits/dtruckhull.png", new[] { "trucka" }, 92, 128, true),
        new("bits/srefhull.png", new[] { "sref" }, 100, 128, true),
        new("bits/srefturret.png", new[] { "sreftur" }, 100, 128, false),
        new("bits/srefcharge1turret.png", new[] { "sreftur1" }, 100, 128, false),
        new("bits/srefcharge2turret.png", new[] { "sreftur2" }, 104, 128, false),
        new("bits/srefcharge3turret.png", new[] { "sreftur3" }, 104, 128, false),
        new("bits/v3hull.png", new[] { "v3" }, 120, 128, true),
        new("bits/v3wohull.png", new[] { "v3wo" }, 120, 128, true),
        new("bits/beaghull.png", new[] { "beag" }, 108, 128, false),
        new("bits/falchull.png", new[] { "falc" }, 96, 128, false),
        new("bits/zephull.png", new[] { "zep" }, 180, 128, false),
        new("bits/shadbody.png", new[] { "shad" }, 184, 128, true),
        new("bits/structures/nalasr-native-turret.png", new[] { "laser" }, 66, 32, false),
    };

    public static void Generate(string gameDir, string runtimeDir, string outputDir)
    {
        var modelNames = Units.SelectMany(u => u.Models)
            .Concat(new[] { "v3rocket", "flaktur", "sam", "gtgcantur", "gtgcanbarl" })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var localMembers = modelNames.SelectMany(n => new[] { n + ".vxl", n + ".hva" })
            .Append("voxels.vpl")
            .ToArray();

        using var ra2 = new MixLoader.MixFile(AssetPathHelper.OpenReadCaseInsensitive(gameDir, "ra2.mix"), "ra2.mix", new[] { "local.mix", "cache.mix" });
        using var local = new MixLoader.MixFile(Member(ra2, "local.mix"), "local.mix", localMembers);
        using var cache = new MixLoader.MixFile(Member(ra2, "cache.mix"), "cache.mix", new[] { "unittem.pal" });

        Ra2VplFile vpl;
        using (var vplStream = Member(local, "voxels.vpl"))
            vpl = new Ra2VplFile(vplStream);

        var palette = new ImmutablePalette(Member(cache, "unittem.pal"), new[] { 0 }, new[] { 1 });
        var colors = Enumerable.Range(0, Palette.Size).Select(palette.GetColor).ToArray();

        var models = new Dictionary<string, LoadedModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in modelNames)
            models[name] = LoadModel(local, name);

        using var rasterizers = new ThreadLocal<Ra2VoxelRasterizer>(() => new Ra2VoxelRasterizer());

        // Unit and fallback sheets rendered with the native RA2 voxel rasterizer.
        Parallel.ForEach(Units, unit =>
        {
            var raster = rasterizers.Value!;
            var partModels = unit.Models.Select(m => models[m]).ToArray();
            RenderUnitSheet(raster, unit, partModels, vpl, colors, outputDir);
        });

        // V3 Rocket 18 PNG sheets (32 facings x 574 poses = 18,368 frames, 150x150).
        RenderV3RocketSheets(rasterizers, models["v3rocket"], vpl, colors, outputDir);

        // Defense turret SHP files (naflak, nasam, gtgcan-native-turret, gtgcan-dense-turret, gtgcan-dense-barrel-0..7).
        RenderDefenseTurrets(rasterizers, models, vpl, runtimeDir, outputDir);

        Console.WriteLine($"[Voxels] Generated {Units.Length} unit sheets, 18 V3 rocket sheets, and 12 defense turret SHPs using native Ra2VoxelRasterizer.");
    }

    static LoadedModel LoadModel(MixLoader.MixFile local, string name)
    {
        Ra2VxlFile vxl;
        using (var vxlStream = Member(local, name + ".vxl"))
            vxl = new Ra2VxlFile(vxlStream);

        Ra2HvaFile? hva = null;
        using (var hvaStream = local.GetStream(name + ".hva"))
        {
            if (hvaStream != null)
            {
                hva = new Ra2HvaFile(hvaStream);
                if (vxl.Limbs.Length > 0)
                    hva.ScaleTranslations(vxl.Limbs[0].Scale);
            }
        }

        return new LoadedModel(vxl, hva);
    }

    static void RenderUnitSheet(Ra2VoxelRasterizer raster, UnitSpec unit, LoadedModel[] parts,
        Ra2VplFile vpl, Color[] colors, string outputDir)
    {
        const int cols = 16;
        var totalFrames = unit.Shadows ? unit.Facings * 2 : unit.Facings;
        var rows = (totalFrames + cols - 1) / cols;
        var width = cols * unit.CellSize;
        var height = rows * unit.CellSize;
        var pixels = new byte[width * height];

        for (var f = 0; f < unit.Facings; ++f)
        {
            var openRaFacing = new WAngle(f * (1024 / unit.Facings));
            var yaw = Ra2VoxelMath.OpenRaAngleToRa2YawRadians(openRaFacing);
            var worldMat = Ra2Matrix3D.Multiply(Ra2VoxelMath.IsoView, Ra2Matrix3D.CreateRotationZ(yaw));

            var body = new byte[unit.CellSize * unit.CellSize];
            if (parts.Length == 2 && !Ra2VoxelMath.DrawBarrelOverTurret(openRaFacing))
            {
                Stamp(raster.RasterizeBody(parts[1].Vxl, parts[1].Hva, 0, worldMat, vpl), body, unit.CellSize);
                Stamp(raster.RasterizeBody(parts[0].Vxl, parts[0].Hva, 0, worldMat, vpl), body, unit.CellSize);
            }
            else
            {
                foreach (var p in parts)
                    Stamp(raster.RasterizeBody(p.Vxl, p.Hva, 0, worldMat, vpl), body, unit.CellSize);
            }

            BlitFrame(body, unit.CellSize, pixels, width, (f % cols) * unit.CellSize, (f / cols) * unit.CellSize);

            if (unit.Shadows)
            {
                var sh = new byte[unit.CellSize * unit.CellSize];
                foreach (var p in parts)
                    StampShadow(raster.RasterizeShadow(p.Vxl, p.Hva, 0, worldMat), sh, body, unit.CellSize);
                var sf = f + unit.Facings;
                BlitFrame(sh, unit.CellSize, pixels, width, (sf % cols) * unit.CellSize, (sf / cols) * unit.CellSize);
            }
        }

        var meta = new Dictionary<string, string>
        {
            ["FrameSize"] = $"{unit.CellSize},{unit.CellSize}",
            ["FrameAmount"] = totalFrames.ToString(),
        };
        var dest = Path.Combine(outputDir, unit.OutputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.WriteAllBytes(dest, new Png(pixels, SpriteFrameType.Indexed8, width, height, colors, meta).Save());
    }

    static void RenderV3RocketSheets(ThreadLocal<Ra2VoxelRasterizer> rasterizers, LoadedModel rocket,
        Ra2VplFile vpl, Color[] colors, string outputDir)
    {
        const int cell = 150;
        const int facings = 32;
        const int poses = 574;
        const int total = facings * poses;
        const int sheetCols = 32;

        Parallel.For(0, 18, sheetIdx =>
        {
            var raster = rasterizers.Value!;
            var startFrame = sheetIdx * 1024;
            var frameCount = Math.Min(1024, total - startFrame);
            var sheetRows = (frameCount + sheetCols - 1) / sheetCols;
            var width = sheetCols * cell;
            var height = sheetRows * cell;
            var pixels = new byte[width * height];

            for (var i = 0; i < frameCount; ++i)
            {
                var globalIdx = startFrame + i;
                var pose = globalIdx / facings;
                var facing = globalIdx % facings;
                var yaw = Ra2VoxelMath.OpenRaAngleToRa2YawRadians(new WAngle(facing * 32));
                float pitchRad = pose <= 60
                    ? (0.21f + (0.5f - 0.21f) * (pose / 60f)) * (MathF.PI * 0.5f)
                    : ((pose - 61) - 256) * (MathF.PI / 512f);

                var rot = Ra2Matrix3D.Multiply(Ra2Matrix3D.CreateRotationZ(yaw), Ra2Matrix3D.CreateRotationY(-pitchRad));
                var worldMat = Ra2Matrix3D.Multiply(Ra2VoxelMath.IsoView, rot);
                var frame = new byte[cell * cell];
                Stamp(raster.RasterizeBody(rocket.Vxl, rocket.Hva, 0, worldMat, vpl), frame, cell);
                BlitFrame(frame, cell, pixels, width, (i % sheetCols) * cell, (i / sheetCols) * cell);
            }

            var meta = new Dictionary<string, string>
            {
                ["FrameSize"] = $"{cell},{cell}",
                ["FrameAmount"] = frameCount.ToString(),
            };
            var dest = Path.Combine(outputDir, FormattableString.Invariant($"bits/v3rocket-{sheetIdx:D2}.png"));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.WriteAllBytes(dest, new Png(pixels, SpriteFrameType.Indexed8, width, height, colors, meta).Save());
        });
    }

    static void RenderDefenseTurrets(ThreadLocal<Ra2VoxelRasterizer> rasterizers, Dictionary<string, LoadedModel> models,
        Ra2VplFile vpl, string runtimeDir, string outputDir)
    {
        const int cell = 256;
        var structDir = Path.Combine(outputDir, "bits", "structures");
        Directory.CreateDirectory(structDir);

        // naflak-native-turret.shp (32 facings).
        WriteShp(Path.Combine(structDir, "naflak-native-turret.shp"), cell, cell, 32, f =>
        {
            var yaw = Ra2VoxelMath.OpenRaAngleToRa2YawRadians(new WAngle(f * 32));
            var worldMat = Ra2Matrix3D.Multiply(Ra2VoxelMath.IsoView, Ra2Matrix3D.CreateRotationZ(yaw));
            return RenderSingle(rasterizers.Value!, models["flaktur"], worldMat, vpl, cell, 1, 2);
        });

        // nasam-native-turret.shp (32 facings x 32 pitches = 1024 frames; pitchStep 8 = horizontal, 0 = +90 deg up).
        WriteShp(Path.Combine(structDir, "nasam-native-turret.shp"), cell, cell, 1024, idx =>
        {
            var facing = idx / 32;
            var pitchStep = idx % 32;
            var yaw = Ra2VoxelMath.OpenRaAngleToRa2YawRadians(new WAngle(facing * 32));
            var pitchRad = (8 - pitchStep) * (MathF.PI * 2f / 32f);
            var rot = Ra2Matrix3D.Multiply(Ra2Matrix3D.CreateRotationZ(yaw), Ra2Matrix3D.CreateRotationY(-pitchRad));
            var worldMat = Ra2Matrix3D.Multiply(Ra2VoxelMath.IsoView, rot);
            return RenderSingle(rasterizers.Value!, models["sam"], worldMat, vpl, cell, 1, 0);
        });

        // gtgcan-native-turret.shp (32 facings; +3,+28 aligns with gtgcan Defaults Offset 0,-30,30).
        WriteShp(Path.Combine(structDir, "gtgcan-native-turret.shp"), cell, cell, 32, f =>
        {
            var yaw = Ra2VoxelMath.OpenRaAngleToRa2YawRadians(new WAngle(f * 32));
            var worldMat = Ra2Matrix3D.Multiply(Ra2VoxelMath.IsoView, Ra2Matrix3D.CreateRotationZ(yaw));
            return RenderSingle(rasterizers.Value!, models["gtgcantur"], worldMat, vpl, cell, 3, 28);
        });

        // gtgcan-dense-turret.shp and gtgcan-dense-barrel-0..7.shp parsed from allied-structures.yaml.
        var yamlText = File.ReadAllText(Path.Combine(runtimeDir, "mods", "ra2", "sequences", "allied-structures.yaml"));
        var gtgIdx = yamlText.IndexOf("\ngtgcan:", StringComparison.Ordinal);
        if (gtgIdx < 0)
            throw new InvalidDataException("Could not find gtgcan sequence in allied-structures.yaml.");
        var gtgBlock = yamlText[gtgIdx..];

        var turretFrames = ParseFramesAfter(gtgBlock, "Filename: gtgcan-dense-turret.shp");
        var turretFacingByFrame = new int[256];
        for (var openraFacing = 0; openraFacing < turretFrames.Length && openraFacing < 256; ++openraFacing)
            if ((uint)turretFrames[openraFacing] < 256)
                turretFacingByFrame[turretFrames[openraFacing]] = openraFacing;

        WriteShp(Path.Combine(structDir, "gtgcan-dense-turret.shp"), cell, cell, 256, frameId =>
        {
            var yaw = Ra2VoxelMath.OpenRaAngleToRa2YawRadians(new WAngle(turretFacingByFrame[frameId] * 4));
            var worldMat = Ra2Matrix3D.Multiply(Ra2VoxelMath.IsoView, Ra2Matrix3D.CreateRotationZ(yaw));
            return RenderSingle(rasterizers.Value!, models["gtgcantur"], worldMat, vpl, cell, 3, 28);
        });

        var barrel = models["gtgcanbarl"];
        Parallel.For(0, 8, part =>
        {
            var partFrames = ParseFramesAfter(gtgBlock, $"Filename: gtgcan-dense-barrel-{part}.shp");
            var maxFrame = partFrames.Max();
            var poseMap = new (int Facing, int Pitch, int Recoil)[maxFrame + 1];
            var baseFacing = part * 32;
            for (var i = 0; i < partFrames.Length; ++i)
            {
                var fid = partFrames[i];
                var fLocal = i / 1504;
                var rem = i % 1504;
                poseMap[fid] = (baseFacing + fLocal, rem / 47, rem % 47);
            }

            WriteShp(Path.Combine(structDir, $"gtgcan-dense-barrel-{part}.shp"), cell, cell, maxFrame + 1, fid =>
            {
                var (facing, pitchStep, recoil) = poseMap[fid];
                var yaw = Ra2VoxelMath.OpenRaAngleToRa2YawRadians(new WAngle(facing * 4));
                var pitchRad = (8 - pitchStep) * (MathF.PI * 2f / 32f);
                float recoilDist = recoil == 0 ? 0f : recoil <= 3 ? recoil * (8f / 3f) : recoil <= 10 ? 8f : MathF.Max(0f, 8f * (1f - (recoil - 10) / 36f));
                var barrelMat = recoilDist > 0f ? Ra2Matrix3D.CreateTranslation(-recoilDist, 0f, 0f) : Ra2Matrix3D.Identity;
                var pitchMat = Ra2Matrix3D.Multiply(
                    Ra2Matrix3D.CreateTranslation(20f, 0f, 34f),
                    Ra2Matrix3D.Multiply(Ra2Matrix3D.CreateRotationY(-pitchRad), Ra2Matrix3D.CreateTranslation(-20f, 0f, -34f)));
                var modelMat = Ra2Matrix3D.Multiply(Ra2Matrix3D.CreateRotationZ(yaw), Ra2Matrix3D.Multiply(pitchMat, barrelMat));
                var worldMat = Ra2Matrix3D.Multiply(Ra2VoxelMath.IsoView, modelMat);
                return RenderSingle(rasterizers.Value!, barrel, worldMat, vpl, cell, 3, 28);
            });
        });
    }

    static byte[] RenderSingle(Ra2VoxelRasterizer raster, LoadedModel model, in Ra2Matrix3D worldMat, Ra2VplFile vpl, int cell, int offsetX = 0, int offsetY = 0)
    {
        var frame = new byte[cell * cell];
        Stamp(raster.RasterizeBody(model.Vxl, model.Hva, 0, worldMat, vpl), frame, cell, offsetX, offsetY);
        return frame;
    }

    static void Stamp(in Ra2VoxelRasterResult result, byte[] frame, int cell, int offsetX = 0, int offsetY = 0)
    {
        var w = result.Size.Width;
        var h = result.Size.Height;
        if (w <= 0 || h <= 0)
            return;

        var left = cell / 2 + offsetX + result.DstX;
        var top = cell / 2 + offsetY + result.DstY;
        for (var y = 0; y < h; ++y)
        {
            var dy = top + y;
            if ((uint)dy >= (uint)cell) continue;
            var srcRow = y * w;
            var dstRow = dy * cell;
            for (var x = 0; x < w; ++x)
            {
                var val = result.Pixels[srcRow + x];
                if (val == 0) continue;
                var dx = left + x;
                if ((uint)dx < (uint)cell)
                    frame[dstRow + dx] = val;
            }
        }
    }

    static void StampShadow(in Ra2VoxelRasterResult result, byte[] shadowFrame, byte[] bodyFrame, int cell)
    {
        var w = result.Size.Width;
        var h = result.Size.Height;
        if (w <= 0 || h <= 0)
            return;

        var left = cell / 2 + result.DstX;
        var top = cell / 2 + result.DstY;
        for (var y = 0; y < h; ++y)
        {
            var dy = top + y;
            if ((uint)dy >= (uint)cell) continue;
            var srcRow = y * w;
            var dstRow = dy * cell;
            for (var x = 0; x < w; ++x)
            {
                if (result.Pixels[srcRow + x] == 0) continue;
                var dx = left + x;
                if ((uint)dx < (uint)cell && bodyFrame[dstRow + dx] == 0)
                    shadowFrame[dstRow + dx] = 1;
            }
        }
    }

    static int[] ParseFramesAfter(string block, string marker)
    {
        var start = block.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
            throw new InvalidDataException($"Missing marker '{marker}' in allied-structures.yaml.");
        var framesPos = block.IndexOf("Frames:", start, StringComparison.Ordinal);
        if (framesPos < 0)
            throw new InvalidDataException($"Missing Frames list after '{marker}'.");
        var lineEnd = block.IndexOf('\n', framesPos);
        var line = lineEnd < 0 ? block[(framesPos + 7)..] : block[(framesPos + 7)..lineEnd];
        return line.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(int.Parse)
            .ToArray();
    }

    static void BlitFrame(byte[] src, int cell, byte[] dst, int dstWidth, int dstX, int dstY)
    {
        for (var y = 0; y < cell; ++y)
            Buffer.BlockCopy(src, y * cell, dst, (dstY + y) * dstWidth + dstX, cell);
    }

    static void WriteShp(string path, int width, int height, int frameCount, Func<int, byte[]> renderFrame)
    {
        var headers = new (ushort X, ushort Y, ushort W, ushort H, byte[] Data)[frameCount];
        Parallel.For(0, frameCount, i =>
        {
            headers[i] = EncodeShpFrameRle(renderFrame(i), width, height);
        });

        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write((ushort)0);
        bw.Write((ushort)width);
        bw.Write((ushort)height);
        bw.Write((ushort)frameCount);

        var dataOffset = (uint)(8 + frameCount * 24);
        for (var i = 0; i < frameCount; ++i)
        {
            var h = headers[i];
            bw.Write(h.X);
            bw.Write(h.Y);
            bw.Write(h.W);
            bw.Write(h.H);
            bw.Write((byte)(h.Data.Length > 0 ? 3 : 0));
            bw.Write((byte)0);
            bw.Write((ushort)0);
            bw.Write(0u);
            bw.Write(0u);
            bw.Write(h.Data.Length > 0 ? dataOffset : 0u);
            dataOffset += (uint)h.Data.Length;
        }

        for (var i = 0; i < frameCount; ++i)
            if (headers[i].Data.Length > 0)
                bw.Write(headers[i].Data);
    }

    static (ushort X, ushort Y, ushort W, ushort H, byte[] Data) EncodeShpFrameRle(byte[] pixels, int width, int height)
    {
        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (var y = 0; y < height; ++y)
        {
            var row = y * width;
            for (var x = 0; x < width; ++x)
            {
                if (pixels[row + x] != 0)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX < minX)
            return (0, 0, 0, 0, Array.Empty<byte>());

        var fw = maxX - minX + 1;
        var fh = maxY - minY + 1;
        using var ms = new MemoryStream(fw * fh);
        var lineBuf = new byte[fw * 2 + 4];
        for (var row = 0; row < fh; ++row)
        {
            var srcRow = (minY + row) * width + minX;
            var pos = 2;
            var col = 0;
            while (col < fw)
            {
                var val = pixels[srcRow + col];
                if (val == 0)
                {
                    var run = 0;
                    while (col < fw && pixels[srcRow + col] == 0 && run < 255)
                    {
                        col++;
                        run++;
                    }
                    lineBuf[pos++] = 0;
                    lineBuf[pos++] = (byte)run;
                }
                else
                {
                    lineBuf[pos++] = val;
                    col++;
                }
            }
            BinaryPrimitives.WriteUInt16LittleEndian(lineBuf.AsSpan(0, 2), (ushort)pos);
            ms.Write(lineBuf, 0, pos);
        }

        return ((ushort)minX, (ushort)minY, (ushort)fw, (ushort)fh, ms.ToArray());
    }

    static Stream Member(MixLoader.MixFile mix, string name) =>
        mix.GetStream(name) ?? throw new FileNotFoundException($"{mix.Name} is missing {name}.");
}
