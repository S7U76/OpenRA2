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
using System.Numerics;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public class RocketeerArmamentInfo : ArmamentInfo, Requires<RocketeerInfo>
	{
		public override object Create(ActorInitializer init) { return new RocketeerArmament(init.Self, this); }
	}

	public class RocketeerArmament : Armament, IGameSaveTraitData
	{
		RocketeerArmament reloadOwner;
		Turreted barrelTurret;
		[Sync] int nextShotFrame;

		public RocketeerArmament(Actor self, RocketeerArmamentInfo info) : base(self, info) { }

		protected override void Created(Actor self)
		{
			reloadOwner = self.TraitsImplementing<RocketeerArmament>().First();
			barrelTurret = self.TraitsImplementing<Turreted>().FirstOrDefault(t => t.Name == Info.Turret);
			base.Created(self);
		}

		// TechnoClass::GetFireError checks the actor's timer after selecting either ranked weapon.
		public override bool IsReloading => IsTraitDisabled
			|| RocketeerTiming.Frame(Actor.World) < (reloadOwner ?? this).nextShotFrame;

		protected override bool NeedsActiveTick()
		{
			return !IsTraitDisabled && (base.NeedsActiveTick() || RocketeerTiming.Frame(Actor.World) < (reloadOwner ?? this).nextShotFrame);
		}

		protected override void Tick(Actor self)
		{
			if (RocketeerTiming.IsStep(self.World))
			{
				FireDelay = Math.Max(0, (reloadOwner ?? this).nextShotFrame - RocketeerTiming.Frame(self.World));
				base.Tick(self);
			}
		}

		protected override bool CanFire(Actor self, in Target target)
		{
			return self.TraitOrDefault<RocketeerNativeTargets>()?.Allows(target) != false
				&& RocketeerTiming.IsStep(self.World) && !IsReloading && !IsTraitPaused
				&& (barrelTurret == null || barrelTurret.HasAchievedDesiredFacing)
				&& RocketeerWeaponRange.Contains(self, target, MaxRange(), Weapon.MinRange)
				&& Weapon.IsValidAgainst(target, self.World, self);
		}
		internal bool ReadyForFiringCycle(Actor self, in Target target) { return !IsTraitDisabled && CanFire(self, target); }

		List<MiniYamlNode> IGameSaveTraitData.IssueTraitData(Actor self)
		{
			return new List<MiniYamlNode>
			{
				new MiniYamlNode("WorldTick", FieldSaver.FormatValue(self.World.WorldTick)),
				new MiniYamlNode("NextShotFrame", FieldSaver.FormatValue((reloadOwner ?? this).nextShotFrame))
			};
		}
		void IGameSaveTraitData.ResolveTraitData(Actor self, List<MiniYamlNode> data)
		{
			if (self.World.IsReplay) return;
			var values = data.ToDictionary(n => n.Key, n => n.Value.Value);
			if (FieldLoader.GetValue<int>("WorldTick", values["WorldTick"]) != self.World.WorldTick) return;
			(reloadOwner ?? this).nextShotFrame = FieldLoader.GetValue<int>("NextShotFrame", values["NextShotFrame"]);
			EnsureActiveTick(self);
		}

		protected override void UpdateBurst(Actor self, in Target target)
		{
			base.UpdateBurst(self, target);
			FireDelay = NativeReloadDelay(Weapon.ReloadDelay, 1, self.World.SharedRandom.Next(3),
				self.IsConditionActive("rank-veteran") || self.IsConditionActive("rank-elite"));
			(reloadOwner ?? this).nextShotFrame = RocketeerTiming.Frame(self.World) + FireDelay;
			EnsureActiveTick(self);
		}

		public static int NativeReloadDelay(int rof, double house, int random, bool veteran)
		{
			var delay = MultiplyTruncate(rof, house, random);
			// INIClass reads VeteranROF through %f before promoting it to the stored double.
			return veteran ? MultiplyTruncate(delay, .6f, 0) : delay;
		}

		internal static int MultiplyTruncate(int value, double multiplier, int addition)
		{
			// Preserve the exact stored multiplier and truncate its binary product toward zero.
			var bits = BitConverter.DoubleToInt64Bits(multiplier);
			var exponent = (int)((bits >> 52) & 0x7ff);
			var mantissa = new BigInteger((bits & 0xfffffffffffffL) | (exponent == 0 ? 0 : 1L << 52));
			var product = value * (bits < 0 ? -mantissa : mantissa);
			var shift = exponent == 0 ? -1074 : exponent - 1075;
			return shift >= 0 ? (int)((product << shift) + addition)
				: (int)((product + (new BigInteger(addition) << -shift)) / (BigInteger.One << -shift));
		}
	}
}
