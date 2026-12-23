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

namespace OpenRA.Mods.RA2.Traits
{
	public static class RocketeerTargetScore
	{
		public readonly struct Coefficients
		{
			public double MyEffectiveness { get; init; }
			public double TargetEffectiveness { get; init; }
			public double SpecialThreat { get; init; }
			public double Strength { get; init; }
			public double Distance { get; init; }
		}

		public readonly struct Values
		{
			public Coefficients Coefficients { get; init; }
			public int TargetClass { get; init; }
			public int TargetHP { get; init; }
			public int TargetStrength { get; init; }
			public int WeaponRange { get; init; }
			public int GuardRange { get; init; }
			public double MyVersus { get; init; }
			public double TargetVersus { get; init; }
			public double SpecialThreat { get; init; }
			public double EnemyHouseBonus { get; init; }
			public bool HasTargetType { get; init; }
			public bool HasMyWeapon { get; init; }
			public bool HasTargetWeapon { get; init; }
			public bool TargetAimsAtSelf { get; init; }
			public bool SelectedEnemy { get; init; }
		}

		// RA2 startup selects 53-bit x87 arithmetic toward zero; retain each operation and spill.
		static double Chop(double rounded, double error)
		{
			if (rounded > 0 && error < 0) return Math.BitDecrement(rounded);
			if (rounded < 0 && error > 0) return Math.BitIncrement(rounded);
			return rounded;
		}

		static double Multiply(double a, double b)
		{
			var rounded = a * b;
			return Chop(rounded, Math.FusedMultiplyAdd(a, b, -rounded));
		}

		static double Add(double a, double b)
		{
			var rounded = a + b;
			var part = rounded - a;
			return Chop(rounded, (a - (rounded - part)) + (b - part));
		}

		static double Divide(double a, int b)
		{
			var rounded = a / b;
			return Chop(rounded, Math.FusedMultiplyAdd(-rounded, b, a));
		}

		public static double Calculate(JumpjetPosition from, JumpjetPosition target, in Values values, JumpjetPosition? origin = null)
		{
			if (!values.HasTargetType) return 0;
			var coefficients = values.Coefficients;
			var score = 0.0;
			if (values.TargetClass == 6 || values.TargetClass == 15 || values.TargetClass == 1 || values.TargetClass == 2)
			{
				if (values.HasTargetWeapon)
				{
					score = Multiply(coefficients.TargetEffectiveness, values.TargetVersus);
					if (values.TargetAimsAtSelf) score = -score;
				}
				score = Add(Multiply(coefficients.SpecialThreat, values.SpecialThreat), score);
				if (values.SelectedEnemy) score = Add(score, values.EnemyHouseBonus);
			}

			if (values.HasMyWeapon) score = Add(Multiply(coefficients.MyEffectiveness, values.MyVersus), score);
			score = Add(Multiply(Divide(values.TargetHP, values.TargetStrength), coefficients.Strength), score);
			var range = (values.HasMyWeapon ? values.WeaponRange : values.GuardRange) / 256;
			var reference = origin ?? from;
			var x = (double)(reference.X - target.X);
			var y = (double)(reference.Y - target.Y);
			var z = (double)(reference.Z - target.Z);
			var squared = Add(Add(Multiply(x, x), Multiply(z, z)), Multiply(y, y));
			var single = (float)squared;
			if (single > squared) single = MathF.BitDecrement(single);
			var distance = (int)JumpjetMath.Sqrt(single);
			if (!origin.HasValue) distance /= 256;
			return Add(Add(Multiply(Math.Max(0, distance - range), coefficients.Distance), score), 100000.0);
		}

		public static int Score(JumpjetPosition from, JumpjetPosition target, in Values values, JumpjetPosition? origin = null)
		{
			return (int)Calculate(from, target, values, origin);
		}
	}
}
