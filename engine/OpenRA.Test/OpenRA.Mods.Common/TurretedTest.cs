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

using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class TurretedTest
	{
		sealed class BodyFacing : IFacing
		{
			public WAngle TurnSpeed { get; set; } = new(34);
			public WAngle Facing { get; set; }
			public WAngle Roll { get; set; }
			public WAngle Pitch { get; set; }
			public WRot Orientation => new(Roll, Pitch, Facing);
		}

		static void SetField(Turreted turret, string name, object value)
		{
			typeof(Turreted).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(turret, value);
		}

		static Turreted CreateTurret(IFacing facing, bool independent)
		{
			var info = new TurretedInfo();
			FieldLoader.LoadField(info, "IndependentFacing", independent.ToString());
			FieldLoader.LoadField(info, "TurnSpeed", "20");
			var turret = new Turreted(new ActorInitializer(null, new TypeDictionary()), info);
			SetField(turret, "facing", facing);
			SetField(turret, "worldFacing", facing.Facing);
			return turret;
		}

		[TestCase(0, 512)]
		[TestCase(512, 0)]
		[TestCase(1000, 40)]
		[TestCase(40, 1000)]
		public void BodyTurnDoesNotCarryIndependentTurret(int start, int end)
		{
			var facing = new BodyFacing { Facing = new WAngle(start) };
			var turret = CreateTurret(facing, true);
			facing.Facing = new WAngle(end);
			Assert.That(turret.WorldOrientation.Yaw, Is.EqualTo(new WAngle(start)));

			SetField(turret, "realignDesired", true);
			for (var tick = 0; tick < 26; tick++)
			{
				var expected = Util.TickFacing(turret.WorldOrientation.Yaw, facing.Facing, new WAngle(20));
				((ITick)turret).Tick(null);
				Assert.That(turret.WorldOrientation.Yaw, Is.EqualTo(expected));
			}

			Assert.That(turret.WorldOrientation.Yaw, Is.EqualTo(facing.Facing));
		}

		[Test]
		public void AimingKeepsWorldTargetWhileBodyTurns()
		{
			var facing = new BodyFacing();
			var turret = CreateTurret(facing, true);
			SetField(turret, "desiredDirection", new WVec(1024, 0, 0));
			for (var tick = 0; tick < 30; tick++)
			{
				var expected = Util.TickFacing(turret.WorldOrientation.Yaw, new WVec(1024, 0, 0).Yaw, new WAngle(20));
				facing.Facing += new WAngle(34);
				((ITick)turret).Tick(null);
				Assert.That(turret.WorldOrientation.Yaw, Is.EqualTo(expected));
			}
		}

		[TestCase(256, 512, 684)]
		[TestCase(768, 480, 340)]
		public void TurretFacesDestinationWhileBodyIsStillTurningAlongPath(int selectedDirection, int pathDirection, int expectedBodyFacing)
		{
			var facing = new BodyFacing();
			var turret = CreateTurret(facing, true);
			var destination = new WAngle(selectedDirection);
			for (var tick = 0; tick < 10; tick++)
			{
				turret.FaceMovementDirection(destination);
				facing.Facing = Util.TickFacing(facing.Facing, new WAngle(pathDirection), facing.TurnSpeed);
				((ITick)turret).Tick(null);
			}

			Assert.That(turret.WorldOrientation.Yaw, Is.EqualTo(destination));
			Assert.That(facing.Facing, Is.EqualTo(new WAngle(expectedBodyFacing)), "Body keeps its original turn rate.");
		}

		[TestCase(20, 0)]
		[TestCase(28, 128)]
		[TestCase(30, 256)]
		[TestCase(32, 768)]
		[TestCase(34, 1000)]
		[TestCase(40, 512)]
		[TestCase(44, 40)]
		public void TurretCompletesFullReversalBeforeHull(int bodyTurnSpeed, int initialFacing)
		{
			var facing = new BodyFacing { Facing = new WAngle(initialFacing), TurnSpeed = new WAngle(bodyTurnSpeed) };
			var turret = CreateTurret(facing, true);
			var destination = facing.Facing + new WAngle(512);
			var turretFinished = -1;
			var bodyFinished = -1;
			for (var tick = 0; tick < 30; tick++)
			{
				var expectedBody = Util.TickFacing(facing.Facing, destination, new WAngle(bodyTurnSpeed));
				turret.FaceMovementDirection(destination);
				facing.Facing = Util.TickFacing(facing.Facing, destination, facing.TurnSpeed);
				((ITick)turret).Tick(null);
				Assert.That(facing.Facing, Is.EqualTo(expectedBody));
				if (turretFinished < 0 && turret.WorldOrientation.Yaw == destination)
					turretFinished = tick;
				if (facing.Facing == destination)
				{
					bodyFinished = tick;
					break;
				}
			}

			Assert.That(turretFinished, Is.GreaterThanOrEqualTo(0));
			Assert.That(bodyFinished, Is.GreaterThan(turretFinished));
		}

		[Test]
		public void NewMovementDirectionReplacesPreviousDirection()
		{
			var facing = new BodyFacing();
			var turret = CreateTurret(facing, true);
			turret.FaceMovementDirection(new WAngle(256));
			((ITick)turret).Tick(null);
			var previous = turret.WorldOrientation.Yaw;
			turret.FaceMovementDirection(new WAngle(768));
			((ITick)turret).Tick(null);
			Assert.That(turret.WorldOrientation.Yaw, Is.EqualTo(Util.TickFacing(previous, new WAngle(768), new WAngle(68))));
		}

		[TestCase(true)]
		[TestCase(false)]
		public void CachedOrientationMatchesOriginalCalculationAsInputsChange(bool independent)
		{
			var facing = new BodyFacing();
			var turret = CreateTurret(facing, independent);
			var info = new BodyOrientationInfo();
			var body = (BodyOrientation)RuntimeHelpers.GetUninitializedObject(typeof(BodyOrientation));
			typeof(BodyOrientation).GetField("info", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(body, info);
			SetField(turret, "body", body);
			for (var i = 0; i < 100; i++)
			{
				facing.Facing = new WAngle(i * 17);
				facing.Pitch = new WAngle(i % 3 * 16);
				facing.Roll = new WAngle(i % 5 * 8);
				var worldFacing = new WAngle(i * 31);
				SetField(turret, "worldFacing", worldFacing);
				SetField(turret, "localOrientation", WRot.FromYaw(new WAngle(i * 23)));
				foreach (var facings in new[] { 0, 32, 128, 0 })
				{
					turret.QuantizedFacings = facings;
					var expected = OriginalOrientation(turret, facing, worldFacing, info);
					Assert.That(turret.WorldOrientation, Is.EqualTo(expected));
					Assert.That(turret.WorldOrientation, Is.EqualTo(expected));
				}
			}
		}

		static WRot OriginalOrientation(Turreted turret, IFacing facing, WAngle worldFacing, BodyOrientationInfo body)
		{
			var result = turret.LocalOrientation.Rotate(facing.Orientation);
			if (turret.Info.IndependentFacing)
				result = result.WithYaw(worldFacing);
			return turret.QuantizedFacings == 0 ? result : WRot.FromYaw(body.QuantizeFacing(result.Yaw, turret.QuantizedFacings));
		}

		[Test, Explicit("Measures repeated firing/render orientation queries; run in Release.")]
		public void OrientationQueryBenchmark()
		{
			var facing = new BodyFacing { Facing = new WAngle(128) };
			var turret = CreateTurret(facing, true);
			var info = new BodyOrientationInfo();
			var body = (BodyOrientation)RuntimeHelpers.GetUninitializedObject(typeof(BodyOrientation));
			typeof(BodyOrientation).GetField("info", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(body, info);
			SetField(turret, "body", body);
			turret.QuantizedFacings = 128;
			var checksum = 0;
			for (var i = 0; i < 10000; i++)
				checksum += turret.WorldOrientation.Yaw.Angle + OriginalOrientation(turret, facing, facing.Facing, info).Yaw.Angle;
			var timer = Stopwatch.StartNew();
			for (var i = 0; i < 2000000; i++)
				checksum += OriginalOrientation(turret, facing, facing.Facing, info).Yaw.Angle;
			var originalMs = timer.Elapsed.TotalMilliseconds;
			timer.Restart();
			for (var i = 0; i < 2000000; i++)
				checksum += turret.WorldOrientation.Yaw.Angle;
			TestContext.WriteLine($"2M queries: original={originalMs:F1}ms cached={timer.Elapsed.TotalMilliseconds:F1}ms checksum={checksum}");
		}

		[Test]
		public void DefaultTurretStillFollowsBody()
		{
			var facing = new BodyFacing();
			var turret = CreateTurret(facing, false);
			facing.Facing = new WAngle(128);
			Assert.That(turret.WorldOrientation.Yaw, Is.EqualTo(facing.Facing));
		}
	}
}
