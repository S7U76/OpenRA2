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
using OpenRA.Effects;
using OpenRA.Graphics;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Calls in an off-map MiG airstrike squadron when the specified armament paints a building target (Yuri's Revenge Boris).")]
	public sealed class YrBorisAirstrikeInfo : ConditionalTraitInfo
	{
		[ActorReference(typeof(AircraftInfo))]
		[FieldLoader.Require]
		[Desc("Aircraft actor spawned for the airstrike (e.g. bpln).")]
		public readonly string UnitType = null;

		[Desc("Armament name that triggers the airstrike when fired.")]
		public readonly string ArmamentName = "buildings";

		[Desc("Number of aircraft in the airstrike squadron.")]
		public readonly int SquadSize = 2;

		[Desc("Formation spacing between aircraft in the squadron.")]
		public readonly WVec SquadOffset = new(-1536, 1536, 0);

		[Desc("Distance past the map edge where aircraft spawn and exit.")]
		public readonly WDist Cordon = new(5120);

		[Desc("Minimum ticks between airstrike calls.")]
		public readonly int RechargeTime = 100;

		[Desc("Quantized approach directions.")]
		public readonly int QuantizedFacings = 32;

		[Desc("Optional sound played when the airstrike is called.")]
		public readonly string LaunchSound = null;

		public override object Create(ActorInitializer init) => new YrBorisAirstrike(this);
	}

	public sealed class YrBorisAirstrike : ConditionalTrait<YrBorisAirstrikeInfo>, INotifyAttack, ITick
	{
		readonly List<Actor> activeSquad = new();
		bool launchPending;
		int cooldown;
		Target paintedTarget = Target.Invalid;

		public YrBorisAirstrike(YrBorisAirstrikeInfo info)
			: base(info) { }

		public bool HasActiveAirstrike => launchPending || activeSquad.Count > 0;

		void ITick.Tick(Actor self)
		{
			if (activeSquad.Count > 0)
			{
				for (var i = activeSquad.Count - 1; i >= 0; i--)
				{
					var plane = activeSquad[i];
					if (plane == null || plane.IsDead || plane.Disposed || !plane.IsInWorld)
						activeSquad.RemoveAt(i);
				}

				if (activeSquad.Count == 0)
					paintedTarget = Target.Invalid;

				// Match YR 1.001 AirstrikeClass: recharge timer only begins counting down once the
				// current MiG squadron has finished its bombing run and exited (or been destroyed).
				return;
			}

			if (!launchPending && cooldown > 0)
				cooldown--;
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			if (IsTraitDisabled || launchPending || activeSquad.Count > 0 || cooldown > 0 || a == null || a.Info.Name != Info.ArmamentName)
				return;

			if (target.Type == TargetType.Invalid)
				return;

			if (!self.World.Map.Rules.Actors.TryGetValue(Info.UnitType, out var aircraftActorInfo))
				return;

			var aircraftInfo = aircraftActorInfo.TraitInfoOrDefault<AircraftInfo>();
			if (aircraftInfo == null)
				return;

			cooldown = Info.RechargeTime;
			launchPending = true;
			paintedTarget = target;

			var capturedTarget = target;
			var groundTarget = target.CenterPosition;
			var facing = new WAngle(1024 * self.World.SharedRandom.Next(Info.QuantizedFacings) / Info.QuantizedFacings);
			var altitude = aircraftInfo.CruiseAltitude.Length;
			var attackRotation = WRot.FromYaw(facing);
			var delta = new WVec(0, -1024, 0).Rotate(attackRotation);
			var airTarget = groundTarget + new WVec(0, 0, altitude);
			var startEdge = airTarget - (self.World.Map.DistanceToEdge(airTarget, -delta) + Info.Cordon).Length * delta / 1024;
			var finishEdge = airTarget + (self.World.Map.DistanceToEdge(airTarget, delta) + Info.Cordon).Length * delta / 1024;
			var owner = self.Owner;

			self.World.AddFrameEndTask(w =>
			{
				launchPending = false;
				if (!string.IsNullOrEmpty(Info.LaunchSound))
					Game.Sound.Play(SoundType.World, Info.LaunchSound, groundTarget);

				w.Add(new Ra2BorisLaserTargetEffect(self, this, capturedTarget));

				for (var i = -Info.SquadSize / 2; i <= Info.SquadSize / 2; i++)
				{
					if (i == 0 && (Info.SquadSize & 1) == 0)
						continue;

					var so = Info.SquadOffset;
					var spawnOffset = new WVec(i * so.Y, -Math.Abs(i) * so.X, 0).Rotate(attackRotation);

					var plane = w.CreateActor(Info.UnitType, new TypeDictionary
					{
						new CenterPositionInit(startEdge + spawnOffset),
						new OwnerInit(owner),
						new FacingInit(facing),
					});

					activeSquad.Add(plane);

					var bomber = plane.TraitOrDefault<AttackBomber>();
					if (capturedTarget.Type == TargetType.Actor)
						bomber?.SetTarget(capturedTarget);
					else
						bomber?.SetTarget(groundTarget);

					plane.QueueActivity(new Fly(plane, Target.FromPos(airTarget + spawnOffset)));
					plane.QueueActivity(new Fly(plane, Target.FromPos(finishEdge + spawnOffset)));
					plane.QueueActivity(new RemoveSelf());
				}
			});
		}

		sealed class Ra2BorisLaserTargetEffect : IEffect, IEffectAboveShroud
		{
			readonly Actor boris;
			readonly YrBorisAirstrike airstrike;
			readonly Target target;
			int age;

			public Ra2BorisLaserTargetEffect(Actor boris, YrBorisAirstrike airstrike, in Target target)
			{
				this.boris = boris;
				this.airstrike = airstrike;
				this.target = target;
			}

			void IEffect.Tick(World world)
			{
				age++;
				var targetAlive = target.Type == TargetType.Actor
					? target.Actor != null && !target.Actor.IsDead && target.Actor.IsInWorld
					: target.Type != TargetType.Invalid;
				if (!airstrike.HasActiveAirstrike || !targetAlive || age > 900)
					world.AddFrameEndTask(w => w.Remove(this));
			}

			IEnumerable<IRenderable> IEffect.Render(WorldRenderer wr) => Array.Empty<IRenderable>();

			IEnumerable<IRenderable> IEffectAboveShroud.RenderAboveShroud(WorldRenderer wr)
			{
				if (!airstrike.HasActiveAirstrike)
					yield break;

				var targetAlive = target.Type == TargetType.Actor
					? target.Actor != null && !target.Actor.IsDead && target.Actor.IsInWorld
					: target.Type != TargetType.Invalid;
				if (!targetAlive)
					yield break;

				var targetPos = target.CenterPosition + new WVec(0, 0, 320);
				if (boris != null && !boris.IsDead && boris.IsInWorld)
				{
					var muzzlePos = boris.CenterPosition + new WVec(0, 0, 512);
					var beamColor = Color.FromArgb(255, 255, 28, 28);
					yield return new Ra2GlowingBeamRenderable(
						new[] { muzzlePos, targetPos },
						beamColor,
						2,
						true,
						0,
						1,
						2048,
						WDist.Zero,
						aboveShroud: true);
				}

				yield return new Ra2BorisTargetMarkerRenderable(targetPos, age, 2048);
			}
		}

		sealed class Ra2BorisTargetMarkerRenderable : IRenderable, IFinalizedRenderable
		{
			readonly WPos pos;
			readonly int age;

			public Ra2BorisTargetMarkerRenderable(WPos pos, int age, int zOffset)
			{
				this.pos = pos;
				this.age = age;
				ZOffset = zOffset;
			}

			public WPos Pos => pos;
			public int ZOffset { get; }
			public bool IsDecoration => true;

			public IRenderable WithZOffset(int zOffset) => new Ra2BorisTargetMarkerRenderable(pos, age, zOffset);
			public IRenderable OffsetBy(in WVec offset) => new Ra2BorisTargetMarkerRenderable(pos + offset, age, ZOffset);
			public IRenderable AsDecoration() => this;
			public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;

			public void Render(WorldRenderer wr)
			{
				var cr = Game.Renderer?.WorldRgbaColorRenderer;
				if (cr == null)
					return;

				var sp = wr.Screen3DPosition(pos);
				var safeZ = wr.Screen3DPosition(wr.Viewport.CenterPosition).Z;
				var center = new float3(sp.X, sp.Y, safeZ);

				var pulse = 0.5f + 0.5f * MathF.Sin(age * 0.35f);
				var outerRadius = 11f + 5f * pulse;
				var innerRadius = 5.5f + 2f * (1f - pulse);
				var angle = age * 0.08f;

				var outerRed = Color.FromArgb((int)(165 + 85 * pulse), 255, 24, 24);
				var innerRed = Color.FromArgb(240, 255, 65, 50);
				var coreHot = Color.FromArgb((int)(195 + 60 * pulse), 255, 195, 185);

				DrawRing(cr, center, outerRadius, 24, 2.2f, outerRed, angle);
				DrawRing(cr, center, innerRadius, 16, 1.6f, innerRed, -angle * 1.4f);

				// Classic pulsing red crosshair ticks around the laser target point.
				var tickStart = outerRadius + 2f;
				var tickEnd = outerRadius + 7.5f;
				for (var i = 0; i < 4; i++)
				{
					var a = angle * 0.5f + i * (MathF.PI * 0.5f);
					var dx = MathF.Cos(a);
					var dy = MathF.Sin(a);
					var p0 = new float3(center.X + dx * tickStart, center.Y + dy * tickStart, safeZ);
					var p1 = new float3(center.X + dx * tickEnd, center.Y + dy * tickEnd, safeZ);
					cr.DrawLine(p0, p1, 2.0f, innerRed, BlendMode.Additive);
				}

				// Bright glowing center laser dot.
				DrawRing(cr, center, 2.2f + pulse * 1.1f, 12, 2.5f, coreHot, 0f);
			}

			static void DrawRing(RgbaColorRenderer cr, float3 center, float radius, int segments, float width, Color color, float angleOffset)
			{
				var step = MathF.PI * 2f / segments;
				var prev = new float3(
					center.X + MathF.Cos(angleOffset) * radius,
					center.Y + MathF.Sin(angleOffset) * radius,
					center.Z);

				for (var i = 1; i <= segments; i++)
				{
					var a = angleOffset + i * step;
					var next = new float3(
						center.X + MathF.Cos(a) * radius,
						center.Y + MathF.Sin(a) * radius,
						center.Z);
					cr.DrawLine(prev, next, width, color, BlendMode.Additive);
					prev = next;
				}
			}

			public void RenderDebugGeometry(WorldRenderer wr) { }
			public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;
		}
	}
}
