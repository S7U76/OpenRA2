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
using System.Linq;
using OpenRA.GameRules;
using OpenRA.Mods.Cnc.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.AresPhobos
{
	[Desc("Phobos LaunchSW warhead: fires one or more SuperWeapons at the impact location (real launch or detached free fire).")]
	public class PhobosLaunchSWWarhead : Warhead
	{
		[Desc("SuperWeapon order name(s) to launch (e.g. AresSW_MySuperWeapon).")]
		public readonly string[] SuperWeapons = Array.Empty<string>();

		[Desc("If true, requires the owner to possess a charged SupportPowerInstance and consumes its charge (LaunchSW.RealLaunch).")]
		public readonly bool RealLaunch = false;

		[Desc("If true, bypasses enemy AresInhibitor structures (LaunchSW.IgnoreInhibitors).")]
		public readonly bool IgnoreInhibitors = false;

		[WeaponReference]
		[Desc("Optional direct fallback weapon payload executed when RealLaunch is false and no owned SupportPower exists.")]
		public readonly string FallbackWeapon = null;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null || firedBy.World == null || target.Type == TargetType.Invalid)
				return;

			var world = firedBy.World;
			var pos = target.CenterPosition;
			if (!IgnoreInhibitors && AresInhibitor.IsInhibitedFor(world, firedBy.Owner, pos))
				return;

			var spm = firedBy.Owner?.PlayerActor?.TraitOrDefault<SupportPowerManager>();
			var launchedAny = false;

			if (spm != null && SuperWeapons.Length > 0)
			{
				foreach (var rawKey in SuperWeapons)
				{
					if (string.IsNullOrWhiteSpace(rawKey))
						continue;

					var key = spm.Powers.Keys.FirstOrDefault(k => k.Equals(rawKey, StringComparison.OrdinalIgnoreCase));
					if (key == null || !spm.Powers.TryGetValue(key, out var inst))
						continue;

					if (RealLaunch)
					{
						if (!inst.Ready)
							continue;

						var order = new Order(key, firedBy.Owner.PlayerActor, Target.FromPos(pos), false);
						inst.Activate(order);
						launchedAny = true;
					}
					else
					{
						var aresPower = inst.Instances.OfType<AresSuperweaponPower>().FirstOrDefault();
						if (aresPower != null)
						{
							aresPower.ExecutePayload(aresPower.Self, pos);
							launchedAny = true;
						}
						else if (inst.Instances.Count > 0)
						{
							var p = inst.Instances[0];
							p.Activate(p.Self, new Order(key, firedBy.Owner.PlayerActor, Target.FromPos(pos), false), spm);
							launchedAny = true;
						}
					}
				}
			}

			if (!launchedAny && !RealLaunch && !string.IsNullOrEmpty(FallbackWeapon)
				&& world.Map.Rules.Weapons.TryGetValue(FallbackWeapon.ToLowerInvariant(), out var fallback))
			{
				world.AddFrameEndTask(w => fallback.Impact(Target.FromPos(pos), firedBy));
			}
		}
	}

	[Desc("Phobos TransactMoney warhead: grants or deducts credits on impact with optional floating cash readout.")]
	public class PhobosTransactMoneyWarhead : Warhead
	{
		[Desc("Amount of credits to add (positive) or subtract (negative) from firer's house (TransactMoney).")]
		public readonly int Amount = 0;

		[Desc("Show floating +$ / -$ text notification (TransactMoney.Display).")]
		public readonly bool Display = true;

		[Desc("Show floating text at firer instead of target (TransactMoney.Display.AtFirer).")]
		public readonly bool DisplayAtFirer = false;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null || Amount == 0 || firedBy.Owner == null)
				return;

			var resources = firedBy.Owner.PlayerActor?.TraitOrDefault<PlayerResources>();
			if (resources == null)
				return;

			var actualDelta = resources.ChangeCash(Amount);
			if (Display && actualDelta != 0)
			{
				var pos = DisplayAtFirer || target.Type == TargetType.Invalid ? firedBy.CenterPosition : target.CenterPosition;
				var color = actualDelta > 0 ? Color.LimeGreen : Color.OrangeRed;
				var text = actualDelta > 0 ? $"+${actualDelta}" : $"-${Math.Abs(actualDelta)}";
				firedBy.World.AddFrameEndTask(w => w.Add(new FloatingText(pos, color, text, 30)));
			}
		}
	}

	[Desc("Phobos RemoveMindControl=yes warhead: frees mind-controlled targets within splash radius.")]
	public class PhobosRemoveMindControlWarhead : Warhead
	{
		public readonly WDist Range = new(512);
		public readonly bool RemovePermanent = true;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null || firedBy.World == null)
				return;

			var pos = target.CenterPosition;
			var victims = Range.Length > 0
				? firedBy.World.FindActorsOnCircle(pos, Range)
				: (target.Type == TargetType.Actor && target.Actor != null ? new[] { target.Actor } : Array.Empty<Actor>());

			foreach (var victim in victims)
			{
				if (victim == null || victim.IsDead || !victim.IsInWorld)
					continue;

				if (!IsValidAgainst(victim, firedBy))
					continue;

				var mc = victim.TraitOrDefault<MindControllable>();
				if (mc != null && (mc.Master != null || (RemovePermanent && mc.IsPermanent)))
					mc.RevokeMindControl(victim, RemovePermanent);
			}
		}
	}

	[Desc("Phobos RemoveDisguise=yes warhead: strips Spy disguise, Mirage disguise, and optional cloak from targets.")]
	public class PhobosRemoveDisguiseWarhead : Warhead
	{
		public readonly WDist Range = new(512);
		public readonly int MirageRevealTicks = 75;
		public readonly bool Uncloak = true;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null || firedBy.World == null)
				return;

			var pos = target.CenterPosition;
			var victims = Range.Length > 0
				? firedBy.World.FindActorsOnCircle(pos, Range)
				: (target.Type == TargetType.Actor && target.Actor != null ? new[] { target.Actor } : Array.Empty<Actor>());

			foreach (var victim in victims)
			{
				if (victim == null || victim.IsDead || !victim.IsInWorld)
					continue;

				if (!IsValidAgainst(victim, firedBy))
					continue;

				var disguise = victim.TraitOrDefault<Disguise>();
				if (disguise != null && disguise.Disguised)
					disguise.DisguiseAs(null);

				var mirage = victim.TraitOrDefault<Mirage>();
				mirage?.Reveal(MirageRevealTicks);

				if (Uncloak)
				{
					foreach (var cloak in victim.TraitsImplementing<Cloak>())
						cloak.Uncloak();
				}
			}
		}
	}

	[Desc("Phobos GiveExperience warhead: grants experience points or promotion levels to matching actors.")]
	public class PhobosGiveExperienceWarhead : Warhead
	{
		[Desc("Raw experience amount granted (GiveExperience).")]
		public readonly int Experience = 0;

		[Desc("Optional promotion levels granted directly.")]
		public readonly int Levels = 0;

		public readonly WDist Range = new(512);
		public readonly bool Silent = false;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null || firedBy.World == null || (Experience <= 0 && Levels <= 0))
				return;

			var pos = target.CenterPosition;
			var victims = Range.Length > 0
				? firedBy.World.FindActorsOnCircle(pos, Range)
				: (target.Type == TargetType.Actor && target.Actor != null ? new[] { target.Actor } : Array.Empty<Actor>());

			foreach (var victim in victims)
			{
				if (victim == null || victim.IsDead || !victim.IsInWorld)
					continue;

				if (!IsValidAgainst(victim, firedBy))
					continue;

				var xp = victim.TraitOrDefault<GainsExperience>();
				if (xp == null || !xp.CanGainLevel)
					continue;

				if (Levels > 0)
					xp.GiveLevels(Levels, Silent);
				else if (Experience > 0)
					xp.GiveExperience(Experience, Silent);
			}
		}
	}
}
