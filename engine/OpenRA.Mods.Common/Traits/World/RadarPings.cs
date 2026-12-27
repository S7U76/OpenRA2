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
using System.Linq;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits
{
	[TraitLocation(SystemActors.World)]
	public class RadarPingsInfo : TraitInfo
	{
		public readonly int FromRadius = 200;
		public readonly int ToRadius = 15;
		public readonly int ShrinkSpeed = 4;
		public readonly float RotationSpeed = 0.12f;
		public readonly bool UseClassicCombatAlerts = false;

		public override object Create(ActorInitializer init) { return new RadarPings(this, init.World); }
	}

	public enum CombatRadarAlert
	{
		BaseAttacked = 3,
		HarvesterAttacked = 4,
		UnitLost = 7,
		SuperweaponDetected = 12,
		AllyAttacked = 16
	}

	public class RadarPings : ITick
	{
		public readonly List<RadarPing> Pings = new();
		readonly RadarPingsInfo info;
		readonly World world;

		public WPos? LastPingPosition;
		public bool UsesClassicCombatAlerts => info.UseClassicCombatAlerts;

		public RadarPings(RadarPingsInfo info, World world = null)
		{
			this.info = info;
			this.world = world;
		}

		void ITick.Tick(Actor self)
		{
			foreach (var ping in Pings.ToArray())
				if (!ping.Tick())
					Pings.Remove(ping);
		}

		static int ComputeClassicSquareRadius(Map map, WPos position, int fallbackRadius)
		{
			if (map == null)
				return Math.Min(fallbackRadius, 120);

			var cell = map.CellContaining(position);
			var uv = cell.ToMPos(map);
			var bounds = map.Bounds;
			var scale = Math.Min(140f / (2 * bounds.Width), 108f / bounds.Height);
			var x = 2 * (uv.U - bounds.Left) + (uv.V & 1);
			var y = uv.V - bounds.Top;
			return Math.Max(16, (int)(scale * Math.Max(Math.Max(x, 2 * bounds.Width - x), Math.Max(y, bounds.Height - y))));
		}

		public RadarPing Add(Func<bool> isVisible, WPos position, Color color, int duration)
		{
			RadarPing ping;
			if (info.UseClassicCombatAlerts)
			{
				var radius = ComputeClassicSquareRadius(world?.Map, position, info.FromRadius);
				ping = new RadarPing(isVisible, position, color, duration, radius, 8, 0, 0.05f)
				{
					UseClassicSquare = true
				};
			}
			else
			{
				ping = new RadarPing(isVisible, position, color, duration,
					info.FromRadius, info.ToRadius, info.ShrinkSpeed, info.RotationSpeed);
			}

			if (ping.IsVisible())
				LastPingPosition = ping.Position;

			Pings.Add(ping);

			return ping;
		}

		public void Remove(RadarPing ping)
		{
			Pings.Remove(ping);
		}

		public bool TryAddCombatAlert(Player recipient, WPos position, CombatRadarAlert alert)
		{
			const int SuppressionDistanceSquared = 8 * 8;
			var world = recipient.World;
			var map = world.Map;
			var cell = map.CellContaining(position);
			if (Pings.Any(p => p.CombatAlert == alert && p.Recipient == recipient
				&& (map.CellContaining(p.Position) - cell).LengthSquared < SuppressionDistanceSquared))
				return false;

			var uv = cell.ToMPos(map);
			var bounds = map.Bounds;
			var scale = Math.Min(140f / (2 * bounds.Width), 108f / bounds.Height);
			var x = 2 * (uv.U - bounds.Left) + (uv.V & 1);
			var y = uv.V - bounds.Top;
			var radius = (int)(scale * Math.Max(Math.Max(x, 2 * bounds.Width - x), Math.Max(y, bounds.Height - y)));
			var visible = alert is CombatRadarAlert.BaseAttacked or CombatRadarAlert.HarvesterAttacked or CombatRadarAlert.SuperweaponDetected;

			// classic RA2 stores duration by event type. The timer starts when the square finishes shrinking.
			var duration = alert switch
			{
				CombatRadarAlert.UnitLost => 200,
				CombatRadarAlert.HarvesterAttacked or CombatRadarAlert.SuperweaponDetected => 400,
				_ => 600
			};
			var color = alert == CombatRadarAlert.SuperweaponDetected ? Color.Yellow : Color.Magenta;
			var ping = new RadarPing(() => visible && world.LocalPlayer == recipient && !recipient.Spectating,
				position, color, duration, radius, 8, 0, 0.05f)
			{
				CombatAlert = alert,
				Recipient = recipient
			};

			if (ping.IsVisible())
				LastPingPosition = position;

			Pings.Add(ping);
			return true;
		}
	}

	public class RadarPing
	{
		public Func<bool> IsVisible;
		public WPos Position;
		public Color Color;
		public int Duration;
		public int FromRadius;
		public int ToRadius;
		public int ShrinkSpeed;
		public float RotationSpeed;
		internal CombatRadarAlert? CombatAlert { get; init; }
		internal bool UseClassicSquare { get; init; }
		internal Player Recipient { get; init; }

		int radius;
		float angle;
		int tick;
		float combatRadius;
		float combatRotation;
		float combatPulse;
		float combatPulseStep;
		int? combatSettledAt;

		public RadarPing(Func<bool> isVisible, WPos position, Color color, int duration,
			int fromRadius, int toRadius, int shrinkSpeed, float rotationSpeed)
		{
			IsVisible = isVisible;
			Position = position;
			Color = color;
			Duration = duration;
			FromRadius = fromRadius;
			ToRadius = toRadius;
			ShrinkSpeed = shrinkSpeed;
			RotationSpeed = rotationSpeed;

			radius = fromRadius;
		}

		public bool Tick()
		{
			if (CombatAlert.HasValue || UseClassicSquare)
			{
				if (tick++ == 0)
				{
					combatRadius = FromRadius;
					angle = MathF.PI / 4;
					combatRotation = RotationSpeed;
					combatPulseStep = 0.1f;
				}

				combatRadius = Math.Max(combatRadius - 1.2f, ToRadius);
				var quarterTurn = Math.PI / 2;
				if (combatRadius - ToRadius >= 0.01f)
					angle += combatRotation;
				else if (!combatSettledAt.HasValue)
				{
					var remaining = (float)(Math.Floor((angle + Math.PI / 4) / quarterTurn) * quarterTurn - angle);
					if (remaining < combatRotation)
					{
						angle += remaining;
						combatSettledAt = tick;
					}
					else
					{
						angle += combatRotation;
						combatRotation = Math.Max(RotationSpeed / 3, combatRotation - RotationSpeed * 0.02f);
					}
				}

				angle %= MathF.Tau;
				combatPulse += combatPulseStep;
				if (combatPulse < 0 || combatPulse > 1)
				{
					combatPulse = combatPulse.Clamp(0, 1);
					combatPulseStep = -combatPulseStep;
				}

				return tick - combatSettledAt.GetValueOrDefault(tick) < Duration;
			}

			if (++tick == Duration)
				return false;

			radius = Math.Max(radius - ShrinkSpeed, ToRadius);
			angle -= RotationSpeed;
			return true;
		}

		internal bool DrawAsCombatAlert => CombatAlert.HasValue || UseClassicSquare;
		internal bool IsCombatAlertVisible => CombatAlert.HasValue
			? tick - combatSettledAt.GetValueOrDefault(tick) < 200
			: tick - combatSettledAt.GetValueOrDefault(tick) < Duration;

		internal IEnumerable<float2> CombatPoints(float2 center)
		{
			var r = tick == 0 ? FromRadius : combatRadius;
			var a = tick == 0 ? MathF.PI / 4 : angle;
			for (var i = 0; i < 4; i++)
				yield return center + (float2.FromAngle(a + i * MathF.PI / 2) * r).ToInt2().ToFloat2();
		}

		internal Color CombatColor
		{
			get
			{
				var level = (int)MathF.Round(128 + 127 * combatPulse);
				if (CombatAlert.HasValue)
				{
					return CombatAlert == CombatRadarAlert.SuperweaponDetected
						? Color.FromArgb(level, level, 0)
						: Color.FromArgb(level, 0, level);
				}

				return Color.FromArgb(Color.A, Color.R * level / 255, Color.G * level / 255, Color.B * level / 255);
			}
		}

		public IEnumerable<float2> Points(float2 center)
		{
			yield return center + radius * float2.FromAngle(angle);
			yield return center + radius * float2.FromAngle((float)(angle + 2 * Math.PI / 3));
			yield return center + radius * float2.FromAngle((float)(angle + 4 * Math.PI / 3));
		}
	}
}
