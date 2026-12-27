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
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OpenRA.FileSystem;
using OpenRA.Network;

namespace OpenRA.Test
{
	[TestFixture]
	public sealed class MapTransferTest
	{
		static readonly byte[] ValidPngBytes =
		{
			0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
			0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52
		};

		static byte[] BuildZip(params (string Name, byte[] Data)[] entries)
		{
			using var ms = new MemoryStream();
			using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
			{
				foreach (var (name, data) in entries)
				{
					var e = archive.CreateEntry(name, CompressionLevel.Optimal);
					using var s = e.Open();
					s.Write(data, 0, data.Length);
				}
			}

			return ms.ToArray();
		}

		[TestCase(TestName = "Packing an uncompressed map folder preserves exact Map.ComputeUID")]
		public void PackFolderPreservesComputeUid()
		{
			var tempDir = Path.Combine(Path.GetTempPath(), "openra2-maptransfer-test-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(tempDir);
			try
			{
				File.WriteAllText(Path.Combine(tempDir, "z-rules.yaml"), "World:\n");
				File.WriteAllText(Path.Combine(tempDir, "map.yaml"), "MapFormat: 12\nTitle: Test Map\n");
				File.WriteAllBytes(Path.Combine(tempDir, "map.bin"), new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
				File.WriteAllText(Path.Combine(tempDir, "a-script.lua"), "WorldLoaded = function() end\n");
				File.WriteAllBytes(Path.Combine(tempDir, "map.png"), ValidPngBytes);

				string folderUid;
				using (var folderPkg = new Folder(tempDir))
					folderUid = Map.ComputeUID(folderPkg);

				Assert.That(MapTransferPackager.TryPackFolderAsOramap(tempDir, out var zipBytes, out var uncompressed, out var error), Is.True, error);
				Assert.That(uncompressed, Is.GreaterThan(0));

				var zipPath = Path.Combine(Path.GetTempPath(), "openra2-maptransfer-test-" + Guid.NewGuid().ToString("N") + ".oramap");
				try
				{
					File.WriteAllBytes(zipPath, zipBytes);
					Assert.That(ZipFileLoader.TryParseReadWritePackage(zipPath, out var zipPkg), Is.True);
					using (zipPkg)
					{
						var zipUid = Map.ComputeUID(zipPkg);
						Assert.That(zipUid, Is.EqualTo(folderUid));
					}
				}
				finally
				{
					if (File.Exists(zipPath))
						File.Delete(zipPath);
				}
			}
			finally
			{
				if (Directory.Exists(tempDir))
					Directory.Delete(tempDir, true);
			}
		}

		[TestCase(TestName = "Oramap validation enforces MapFormat and map.png rules")]
		public void ValidateOramapFormatAndPngRules()
		{
			var valid12 = BuildZip(
				("map.bin", new byte[] { 1, 2, 3 }),
				("map.png", ValidPngBytes),
				("map.yaml", Encoding.UTF8.GetBytes("MapFormat: 12\nTitle: OK\n")),
				("script.lua", Encoding.UTF8.GetBytes("-- ok\n")));

			Assert.That(MapTransferPackager.TryValidateOramapArchive(valid12, out _, out var err12), Is.True, err12);

			var format11WithPng = BuildZip(
				("map.bin", new byte[] { 1, 2, 3 }),
				("map.png", ValidPngBytes),
				("map.yaml", Encoding.UTF8.GetBytes("MapFormat: 11\nTitle: LegacyWithPng\n")));

			Assert.That(MapTransferPackager.TryValidateOramapArchive(format11WithPng, out _, out _), Is.False);

			var format11WithoutPng = BuildZip(
				("map.bin", new byte[] { 1, 2, 3 }),
				("map.yaml", Encoding.UTF8.GetBytes("MapFormat: 11\nTitle: LegacyNoPng\n")));

			Assert.That(MapTransferPackager.TryValidateOramapArchive(format11WithoutPng, out _, out var err11), Is.True, err11);

			var format10 = BuildZip(
				("map.bin", new byte[] { 1, 2, 3 }),
				("map.yaml", Encoding.UTF8.GetBytes("MapFormat: 10\nTitle: Unsupported\n")));

			Assert.That(MapTransferPackager.TryValidateOramapArchive(format10, out _, out _), Is.False);

			var fakePng = BuildZip(
				("map.bin", new byte[] { 1, 2, 3 }),
				("map.png", Encoding.ASCII.GetBytes("NOT_A_REAL_PNG_FILE")),
				("map.yaml", Encoding.UTF8.GetBytes("MapFormat: 12\nTitle: FakePng\n")));

			Assert.That(MapTransferPackager.TryValidateOramapArchive(fakePng, out _, out _), Is.False);
		}

		[TestCase(TestName = "Oramap validation rejects unallowed files, path traversal, and duplicates")]
		public void ValidateOramapSecurityRejections()
		{
			var smuggledExe = BuildZip(
				("map.bin", new byte[] { 1, 2, 3 }),
				("map.yaml", Encoding.UTF8.GetBytes("MapFormat: 12\n")),
				("payload.exe", new byte[] { 0x4D, 0x5A }));

			Assert.That(MapTransferPackager.TryValidateOramapArchive(smuggledExe, out _, out _), Is.False);

			var traversal = BuildZip(
				("map.bin", new byte[] { 1, 2, 3 }),
				("map.yaml", Encoding.UTF8.GetBytes("MapFormat: 12\n")),
				("../evil.yaml", Encoding.UTF8.GetBytes("World:\n")));

			Assert.That(MapTransferPackager.TryValidateOramapArchive(traversal, out _, out _), Is.False);

			var subdir = BuildZip(
				("map.bin", new byte[] { 1, 2, 3 }),
				("map.yaml", Encoding.UTF8.GetBytes("MapFormat: 12\n")),
				("sub/extra.yaml", Encoding.UTF8.GetBytes("World:\n")));

			Assert.That(MapTransferPackager.TryValidateOramapArchive(subdir, out _, out _), Is.False);

			var caseDuplicate = BuildZip(
				("map.bin", new byte[] { 1, 2, 3 }),
				("map.yaml", Encoding.UTF8.GetBytes("MapFormat: 12\n")),
				("rules.yaml", Encoding.UTF8.GetBytes("World:\n")),
				("RULES.YAML", Encoding.UTF8.GetBytes("World:\n")));

			Assert.That(MapTransferPackager.TryValidateOramapArchive(caseDuplicate, out _, out _), Is.False);
		}

		[TestCase(TestName = "Unpack rejects GZip bomb, ZIP bomb, SHA-256 mismatch, and disallowed extensions")]
		public void ValidateBombsChecksumsAndExtensions()
		{
			// GZip bomb: 26 MB of zeros compresses to ~26 KB, must be rejected by 25 MB uncompressed cap.
			var oversizedRaw = new byte[MapTransferProtocol.MaxUncompressedMapBytes + 1024 * 1024];
			var gzipBomb = MapTransferPackager.CompressGZip(oversizedRaw);
			Assert.That(gzipBomb.Length, Is.LessThan(100 * 1024));

			var gzipSha = MapTransferProtocol.ComputeSha256Hex(gzipBomb);
			Assert.That(MapTransferPackager.TryUnpackAndValidatePayload(
				gzipBomb, ".mpr", MapTransferProtocol.CompressionGZip, gzipSha, new[] { "Mpr" }, out _, out _), Is.False);

			// ZIP bomb: 26 MB of zeros inside map.bin compresses to ~26 KB, must be rejected.
			var zipBomb = BuildZip(
				("map.yaml", Encoding.UTF8.GetBytes("MapFormat: 12\n")),
				("map.bin", oversizedRaw));
			Assert.That(zipBomb.Length, Is.LessThan(100 * 1024));
			Assert.That(MapTransferPackager.TryValidateOramapArchive(zipBomb, out _, out _), Is.False);

			// Valid .mpr / .yrm gzipped payload + SHA-256 verification + extension allowlist per mod.
			var sampleMpr = Encoding.UTF8.GetBytes("[Basic]\nName=Test\n");
			var compressedMpr = MapTransferPackager.CompressGZip(sampleMpr);
			var mprSha = MapTransferProtocol.ComputeSha256Hex(compressedMpr);

			Assert.That(MapTransferPackager.TryUnpackAndValidatePayload(
				compressedMpr, ".mpr", MapTransferProtocol.CompressionGZip, mprSha, new[] { "Mix", "Mpr" }, out var unpacked, out var err), Is.True, err);
			Assert.That(unpacked, Is.EqualTo(sampleMpr));

			// Wrong SHA-256 rejected.
			Assert.That(MapTransferPackager.TryUnpackAndValidatePayload(
				compressedMpr, ".mpr", MapTransferProtocol.CompressionGZip, new string('0', 64), new[] { "Mix", "Mpr" }, out _, out _), Is.False);

			// .yrm blocked for base RA2 (no "Yrm" in PackageFormats), allowed for YR.
			Assert.That(MapTransferPackager.TryUnpackAndValidatePayload(
				compressedMpr, ".yrm", MapTransferProtocol.CompressionGZip, mprSha, new[] { "Mix", "Mpr" }, out _, out _), Is.False);
			Assert.That(MapTransferPackager.TryUnpackAndValidatePayload(
				compressedMpr, ".yrm", MapTransferProtocol.CompressionGZip, mprSha, new[] { "Mix", "Mpr", "Yrm" }, out _, out var yrmErr), Is.True, yrmErr);
		}

		[TestCase(TestName = "Replay filter excludes transfer orders and preserves normal lobby orders")]
		public void ReplayFilterExcludesOnlyMapTransferOrders()
		{
			Assert.That(MapTransferProtocol.ShouldExcludeFromReplay(Order.FromTargetString(MapTransferProtocol.ChunkOrder, "abc", true)), Is.True);
			Assert.That(MapTransferProtocol.ShouldExcludeFromReplay(Order.FromTargetString(MapTransferProtocol.ReadyOrder, "1", true)), Is.True);
			Assert.That(MapTransferProtocol.ShouldExcludeFromReplay(Order.Command("map_info deadbeef")), Is.True);
			Assert.That(MapTransferProtocol.ShouldExcludeFromReplay(Order.Command("map_ack deadbeef 4")), Is.True);
			Assert.That(MapTransferProtocol.ShouldExcludeFromReplay(Order.Command("map_cancel")), Is.True);

			Assert.That(MapTransferProtocol.ShouldExcludeFromReplay(Order.Chat("hello")), Is.False);
			Assert.That(MapTransferProtocol.ShouldExcludeFromReplay(Order.Command("state Ready")), Is.False);
			Assert.That(MapTransferProtocol.ShouldExcludeFromReplay(Order.FromTargetString("StartGame", "", true)), Is.False);
		}

		[TestCase(TestName = "Chunk message formatting and safe filename sanitization round-trip cleanly")]
		public void ChunkFormattingAndSafeFileName()
		{
			var raw = new byte[] { 10, 20, 30, 40, 50 };
			var msg = MapTransferProtocol.FormatChunkMessage("abcdef123456", 7, 4, raw, 0, raw.Length);
			Assert.That(MapTransferProtocol.TryParseChunkMessage(msg, out var uid, out var idx, out var ackEvery, out var decoded), Is.True);
			Assert.That(uid, Is.EqualTo("abcdef123456"));
			Assert.That(idx, Is.EqualTo(7));
			Assert.That(ackEvery, Is.EqualTo(4));
			Assert.That(decoded, Is.EqualTo(raw));

			var safe = MapTransferProtocol.BuildSafeFileName("../../Evil:Map*? Name", "deadbeef12345678", ".YRM");
			Assert.That(safe, Is.EqualTo("EvilMap_Name-deadbeef.yrm"));
			Assert.That(safe.Contains(".."), Is.False);
			Assert.That(safe.Contains('/'), Is.False);
			Assert.That(safe.Contains('\\'), Is.False);
		}

		sealed class SimGuest
		{
			public int Id;
			public int TotalChunks;
			public int NextToSend;
			public int AckedUpTo = -1;
			public readonly Dictionary<int, double> SentAt = new();
			public double LastFwdArrive;
			public double LastRevArrive;
			public int ReceivedContiguous = -1;
			public int ChunksSinceAck;
			public double LastAckSent = -1.0;
			public bool DeferredAckScheduled;
			public double? DoneTime;
			public readonly List<double> AckTimes = new();
		}

		sealed class BurstyJitter
		{
			readonly double maxSec;
			readonly Random rng;
			bool fwdBurst;
			bool revBurst;
			double fwdSwitch;
			double revSwitch;

			public BurstyJitter(double maxMs, Random rng)
			{
				maxSec = maxMs / 1000.0;
				this.rng = rng;
				fwdSwitch = 0.3 + rng.NextDouble() * 1.2;
				revSwitch = 0.3 + rng.NextDouble() * 1.2;
			}

			public double Sample(double now, bool forward)
			{
				if (maxSec <= 0)
					return 0.0;

				if (forward)
				{
					while (now >= fwdSwitch)
					{
						fwdBurst = !fwdBurst;
						fwdSwitch += fwdBurst ? (0.5 + rng.NextDouble() * 1.5) : (0.8 + rng.NextDouble() * 1.7);
					}

					return fwdBurst ? (0.75 + rng.NextDouble() * 0.25) * maxSec : rng.NextDouble() * 0.15 * maxSec;
				}
				else
				{
					while (now >= revSwitch)
					{
						revBurst = !revBurst;
						revSwitch += revBurst ? (0.5 + rng.NextDouble() * 1.5) : (0.8 + rng.NextDouble() * 1.7);
					}

					return revBurst ? (0.75 + rng.NextDouble() * 0.25) * maxSec : rng.NextDouble() * 0.15 * maxSec;
				}
			}
		}

		sealed class SimResult
		{
			public double FinishSec;
			public double PingAvgMs;
			public double PingP95Ms;
			public double PingMaxMs;
			public double ChatMaxMs;
			public int PeakAcksPerSec;
			public readonly List<(double TimeSec, double DelayMs)> PingSamples = new();
			public readonly Dictionary<int, long> WireBytesPerSec = new();
		}

		static SimResult RunProductionRateControllerSim(
			double mapSizeMb,
			Func<double, double> uploadBpsAt,
			int guestCount,
			double baseRttMs,
			double burstyJitterMs,
			int seed)
		{
			var rng = new Random(seed);
			var jitter = new BurstyJitter(burstyJitterMs, rng);
			var totalChunks = (int)Math.Ceiling((mapSizeMb * 1024 * 1024) / MapTransferProtocol.ChunkSizeBytes);
			var baseOneWay = (baseRttMs / 1000.0) / 2.0;

			var controller = new MapTransferRateController();
			controller.Reset(0, baseRttMs / 1000.0);

			var guests = Enumerable.Range(0, guestCount).Select(i => new SimGuest { Id = i, TotalChunks = totalChunks }).ToArray();
			var eq = new PriorityQueue<(double Time, long Seq, Action Run), (double, long)>();
			var seq = 0L;

			void Schedule(double time, Action action)
			{
				var s = ++seq;
				eq.Enqueue((time, s, action), (time, s));
			}

			// Realistic strict FIFO host upload bottleneck (Ping & Chat wait behind all in-flight chunks!)
			var linkBusyUntil = 0.0;
			var linkQueue = new Queue<(int WireBytes, Action<double> OnTxDone)>();

			void PumpLink(double now)
			{
				if (now < linkBusyUntil || linkQueue.Count == 0)
					return;

				var (wb, cb) = linkQueue.Dequeue();
				var bps = uploadBpsAt(now);
				linkBusyUntil = now + (wb / (bps / 8.0));
				Schedule(linkBusyUntil, () =>
				{
					cb(linkBusyUntil);
					PumpLink(linkBusyUntil);
				});
			}

			void EnqueueLink(double now, int wireBytes, Action<double> onTxDone)
			{
				linkQueue.Enqueue((wireBytes, onTxDone));
				PumpLink(now);
			}

			var result = new SimResult();
			var chatDelays = new List<double>();
			var rrCursor = 0;

			void TrySendClientAck(double now, SimGuest g, bool force)
			{
				if (g.ChunksSinceAck == 0)
					return;

				var minInterval = MapTransferProtocol.MinAckIntervalMs / 1000.0;
				if (!force && g.LastAckSent >= 0 && (now - g.LastAckSent) + 1e-9 < minInterval)
				{
					if (!g.DeferredAckScheduled)
					{
						g.DeferredAckScheduled = true;
						Schedule(g.LastAckSent + minInterval, () =>
						{
							g.DeferredAckScheduled = false;
							if (!g.DoneTime.HasValue && g.ChunksSinceAck > 0)
								TrySendClientAck(g.LastAckSent + minInterval, g, false);
						});
					}

					return;
				}

				var acked = g.ReceivedContiguous;
				g.ChunksSinceAck = 0;
				g.LastAckSent = now;
				g.AckTimes.Add(now);

				var arr = Math.Max(g.LastRevArrive, now + baseOneWay + jitter.Sample(now, false));
				g.LastRevArrive = arr;
				Schedule(arr, () => OnServerAck(arr, g, acked));
			}

			void SendChunks(double now)
			{
				var activeCount = guests.Count(x => !x.DoneTime.HasValue);
				if (activeCount == 0)
					return;

				var globalCap = controller.SharedCapChunks;
				var perGuestCap = controller.PerGuestCapChunks(activeCount);
				var ackEvery = controller.AckEveryChunks(activeCount);

				while (guests.Where(x => !x.DoneTime.HasValue).Sum(x => Math.Max(0, x.NextToSend - 1 - x.AckedUpTo)) < globalCap)
				{
					var sentAny = false;
					for (var offset = 0; offset < guests.Length; offset++)
					{
						var g = guests[(rrCursor + offset) % guests.Length];
						if (g.DoneTime.HasValue || g.NextToSend >= g.TotalChunks)
							continue;

						var inFlight = Math.Max(0, g.NextToSend - 1 - g.AckedUpTo);
						if (inFlight >= perGuestCap)
							continue;

						var cidx = g.NextToSend++;
						g.SentAt[cidx] = now;
						rrCursor = (g.Id + 1) % guests.Length;
						sentAny = true;

						EnqueueLink(now, MapTransferProtocol.ApproxWireBytesPerChunk, txDone =>
						{
							var arr = Math.Max(g.LastFwdArrive, txDone + baseOneWay + jitter.Sample(txDone, true));
							g.LastFwdArrive = arr;
							Schedule(arr, () =>
							{
								g.ReceivedContiguous = cidx;
								g.ChunksSinceAck++;
								if (cidx == g.TotalChunks - 1)
								{
									g.DoneTime = arr;
									TrySendClientAck(arr, g, true);
								}
								else if (g.ChunksSinceAck >= ackEvery)
									TrySendClientAck(arr, g, false);
								else if (!g.DeferredAckScheduled)
								{
									g.DeferredAckScheduled = true;
									var fireAt = arr + (MapTransferProtocol.DeferredAckTimeoutMs / 1000.0);
									Schedule(fireAt, () =>
									{
										g.DeferredAckScheduled = false;
										if (!g.DoneTime.HasValue && g.ChunksSinceAck > 0)
											TrySendClientAck(fireAt, g, false);
									});
								}
							});
						});

						break;
					}

					if (!sentAny)
						break;
				}
			}

			void OnServerAck(double now, SimGuest g, int acked)
			{
				if (acked <= g.AckedUpTo)
					return;

				var newlyAcked = acked - g.AckedUpTo;
				g.AckedUpTo = acked;

				var sec = (int)now;
				result.WireBytesPerSec[sec] = result.WireBytesPerSec.GetValueOrDefault(sec) + (long)newlyAcked * MapTransferProtocol.ApproxWireBytesPerChunk;

				var sampleRtt = g.SentAt.TryGetValue(acked, out var sentAt) ? Math.Max(0.001, now - sentAt) : 0.0;
				controller.RecordAck((long)(now * 1000.0), newlyAcked, sampleRtt);
				SendChunks(now);
			}

			void SchedulePing(double t)
			{
				Schedule(t, () =>
				{
					if (guests.All(g => g.DoneTime.HasValue))
						return;

					var df = baseOneWay + jitter.Sample(t, true);
					var dr = baseOneWay + jitter.Sample(t, false);
					var unloaded = df + dr + (64.0 / (uploadBpsAt(t) / 8.0));
					EnqueueLink(t, 64, txDone =>
					{
						var actual = (txDone - t) + df + dr;
						result.PingSamples.Add((t, Math.Max(0.0, (actual - unloaded) * 1000.0)));
					});
					SchedulePing(t + 1.0);
				});
			}

			void ScheduleChat(double t)
			{
				Schedule(t, () =>
				{
					if (guests.All(g => g.DoneTime.HasValue))
						return;

					var df = baseOneWay + jitter.Sample(t, true);
					var unloaded = df + (128.0 / (uploadBpsAt(t) / 8.0));
					EnqueueLink(t, 128, txDone =>
					{
						var actual = (txDone - t) + df;
						chatDelays.Add(Math.Max(0.0, (actual - unloaded) * 1000.0));
					});
					ScheduleChat(t + 0.7);
				});
			}

			SchedulePing(0.25);
			ScheduleChat(0.40);
			SendChunks(0.0);

			while (eq.Count > 0)
			{
				var ev = eq.Dequeue();
				if (ev.Time > 600.0 || guests.All(g => g.DoneTime.HasValue))
					break;

				ev.Run();
			}

			result.FinishSec = guests.Max(g => g.DoneTime ?? 600.0);
			var pings = result.PingSamples.Select(p => p.DelayMs).OrderBy(v => v).ToList();
			result.PingAvgMs = pings.Count > 0 ? pings.Average() : 0.0;
			result.PingP95Ms = pings.Count > 0 ? pings[Math.Min(pings.Count - 1, (int)(pings.Count * 0.95))] : 0.0;
			result.PingMaxMs = pings.Count > 0 ? pings[^1] : 0.0;
			result.ChatMaxMs = chatDelays.Count > 0 ? chatDelays.Max() : 0.0;

			foreach (var g in guests)
			{
				var j = 0;
				for (var i = 0; i < g.AckTimes.Count; i++)
				{
					while (g.AckTimes[j] < g.AckTimes[i] - 1.0)
						j++;
					result.PeakAcksPerSec = Math.Max(result.PeakAcksPerSec, i - j + 1);
				}
			}

			return result;
		}

		[TestCase(TestName = "Rate controller keeps 1 Mbit 3-guest ping and chat delay under 500ms under bursty jitter")]
		public void RateController1MbitThreeGuestsUnder500Ms()
		{
			var res = RunProductionRateControllerSim(
				mapSizeMb: 4.0,
				uploadBpsAt: _ => 1_000_000.0,
				guestCount: 3,
				baseRttMs: 100.0,
				burstyJitterMs: 80.0,
				seed: 1);

			TestContext.Progress.WriteLine(
				$"[1 Mbit / 3 guests / bursty 80ms] time={res.FinishSec:F1}s, ping avg={res.PingAvgMs:0}ms p95={res.PingP95Ms:0}ms max={res.PingMaxMs:0}ms, chat max={res.ChatMaxMs:0}ms, peak_acks={res.PeakAcksPerSec}/s");

			Assert.That(res.FinishSec, Is.LessThan(150.0));
			Assert.That(res.PingMaxMs, Is.LessThan(500.0));
			Assert.That(res.ChatMaxMs, Is.LessThan(500.0));
			Assert.That(res.PeakAcksPerSec, Is.LessThanOrEqualTo(40));
		}

		[TestCase(TestName = "Rate controller scales on 20 Mbit, high RTT (500ms), and recovers from mid-transfer drops")]
		public void RateControllerFastLinkHighRttAndRecovery()
		{
			var fast20 = RunProductionRateControllerSim(
				mapSizeMb: 8.0,
				uploadBpsAt: _ => 20_000_000.0,
				guestCount: 3,
				baseRttMs: 100.0,
				burstyJitterMs: 80.0,
				seed: 2);

			TestContext.Progress.WriteLine(
				$"[20 Mbit / 3 guests / bursty 80ms] time={fast20.FinishSec:F1}s, ping avg={fast20.PingAvgMs:0}ms max={fast20.PingMaxMs:0}ms, peak_acks={fast20.PeakAcksPerSec}/s");

			Assert.That(fast20.FinishSec, Is.LessThan(20.0));
			Assert.That(fast20.PeakAcksPerSec, Is.LessThanOrEqualTo(40));

			var highRtt = RunProductionRateControllerSim(
				mapSizeMb: 8.0,
				uploadBpsAt: _ => 20_000_000.0,
				guestCount: 1,
				baseRttMs: 500.0,
				burstyJitterMs: 80.0,
				seed: 3);

			TestContext.Progress.WriteLine(
				$"[20 Mbit / 1 guest / 500ms RTT / bursty 80ms] time={highRtt.FinishSec:F1}s, ping max={highRtt.PingMaxMs:0}ms, peak_acks={highRtt.PeakAcksPerSec}/s");

			Assert.That(highRtt.FinishSec, Is.LessThan(30.0));
			Assert.That(highRtt.PeakAcksPerSec, Is.LessThanOrEqualTo(40));

			var dynamicBw = RunProductionRateControllerSim(
				mapSizeMb: 8.0,
				uploadBpsAt: t => t < 3.0 ? 20_000_000.0 : (t < 15.0 ? 1_000_000.0 : 20_000_000.0),
				guestCount: 1,
				baseRttMs: 100.0,
				burstyJitterMs: 80.0,
				seed: 1);

			var steadySlowMaxPing = dynamicBw.PingSamples.Where(p => p.TimeSec >= 8.0 && p.TimeSec < 15.0).Select(p => p.DelayMs).DefaultIfEmpty(0).Max();
			var recoveredRateKb = dynamicBw.WireBytesPerSec.Where(kv => kv.Key >= 17).Select(kv => kv.Value / 1024.0).DefaultIfEmpty(0).Max();

			TestContext.Progress.WriteLine(
				$"[20->1->20 Mbit / 1 guest] total={dynamicBw.FinishSec:F1}s, steady 1Mbit maxPing={steadySlowMaxPing:0}ms, recoveredPeak={recoveredRateKb:0}KB/s");

			Assert.That(steadySlowMaxPing, Is.LessThan(500.0));
			Assert.That(recoveredRateKb, Is.GreaterThan(1500.0));
		}
	}
}
