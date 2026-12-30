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

using System.Linq;
using OpenRA.Effects;
using OpenRA.GameRules;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Yuri's Revenge Psychic Dominator superweapon: deals shockwave area damage and permanently mind-controls surviving susceptible units.")]
	public class YrPsychicDominatorPowerInfo : SupportPowerInfo, IRulesetLoaded
	{
		[WeaponReference]
		[Desc("Optional weapon detonated on impact for Psychic Dominator blast damage.")]
		public readonly string DamageWeapon = null;

		[Desc("Radius within which surviving units are permanently mind-controlled.")]
		public readonly WDist ControlRadius = WDist.FromCells(3);

		[Desc("Delay (in ticks) between activation and Psychic Dominator impact.")]
		public readonly int Deferment = 0;

		[Desc("Player relationships that can be permanently mind-controlled.")]
		public readonly PlayerRelationship ValidRelationships = PlayerRelationship.Enemy | PlayerRelationship.Neutral;

		[Desc("Target types immune to permanent mind control.")]
		public readonly BitSet<TargetableType> ImmuneTargetTypes = new("Building", "Aircraft");

		[Desc("Require MindControllable trait on targets to be permanently captured.")]
		public readonly bool RequireMindControllable = true;

		[Desc("Sound played when the Psychic Dominator strikes.")]
		public readonly string ImpactSound = null;

		[Desc("Optional buildup cloud sprite image played immediately on activation.")]
		public readonly string FirstEffectImage = null;

		[SequenceReference(nameof(FirstEffectImage), allowNullImage: true)]
		public readonly string FirstEffectSequence = null;

		[Desc("Optional impact wave sprite image played when the Psychic Dominator strikes.")]
		public readonly string SecondEffectImage = null;

		[SequenceReference(nameof(SecondEffectImage), allowNullImage: true)]
		public readonly string SecondEffectSequence = null;

		[PaletteReference]
		public readonly string EffectPalette = "effect";

		public WeaponInfo DamageWeaponInfo { get; private set; }

		public override void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			if (!string.IsNullOrEmpty(DamageWeapon))
			{
				var key = DamageWeapon.ToLowerInvariant();
				if (!rules.Weapons.TryGetValue(key, out var weapon))
					throw new YamlException($"Weapons Ruleset does not contain an entry '{key}'");
				DamageWeaponInfo = weapon;
			}

			base.RulesetLoaded(rules, ai);
		}

		public override object Create(ActorInitializer init) => new YrPsychicDominatorPower(init.Self, this);
	}

	public class YrPsychicDominatorPower : SupportPower
	{
		readonly YrPsychicDominatorPowerInfo info;

		public YrPsychicDominatorPower(Actor self, YrPsychicDominatorPowerInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			self.World.OrderGenerator = new YrSelectSuperweaponTarget(order, manager, info, MouseButton.Left);
		}

		public static bool CanPermanentlyControl(
			PlayerRelationship relationship,
			PlayerRelationship validRelationships,
			bool hasMindControllable,
			bool requireMindControllable,
			BitSet<TargetableType> actorTypes,
			BitSet<TargetableType> immuneTypes)
		{
			if (!validRelationships.HasRelationship(relationship))
				return false;

			if (requireMindControllable && !hasMindControllable)
				return false;

			if (!immuneTypes.IsEmpty && actorTypes.Overlaps(immuneTypes))
				return false;

			return true;
		}

		public override void Activate(Actor self, Order order, SupportPowerManager manager)
		{
			base.Activate(self, order, manager);
			PlayLaunchSounds();

			var targetPos = order.Target.CenterPosition;
			var owner = self.Owner;

			if (!string.IsNullOrEmpty(info.FirstEffectImage) && !string.IsNullOrEmpty(info.FirstEffectSequence))
				self.World.AddFrameEndTask(w => w.Add(new SpriteEffect(targetPos, w, info.FirstEffectImage, info.FirstEffectSequence, info.EffectPalette)));

			void Strike(World w)
			{
				if (!string.IsNullOrEmpty(info.ImpactSound))
					Game.Sound.Play(SoundType.World, info.ImpactSound, targetPos);

				w.WorldActor.TraitOrDefault<ScreenShaker>()?.AddEffect(25, targetPos, 5);

				if (!string.IsNullOrEmpty(info.SecondEffectImage) && !string.IsNullOrEmpty(info.SecondEffectSequence))
					w.Add(new SpriteEffect(targetPos, w, info.SecondEffectImage, info.SecondEffectSequence, info.EffectPalette));

				if (info.DamageWeaponInfo != null)
				{
					var args = new WarheadArgs
					{
						Weapon = info.DamageWeaponInfo,
						Source = targetPos,
						SourceActor = self.Disposed ? owner.PlayerActor : self,
						WeaponTarget = Target.FromPos(targetPos)
					};
					info.DamageWeaponInfo.Impact(Target.FromPos(targetPos), args);
				}

				var targets = w.FindActorsInCircle(targetPos, info.ControlRadius)
					.Where(a => !a.IsDead && a.IsInWorld && !a.Disposed
						&& CanPermanentlyControl(
							owner.RelationshipWith(a.Owner),
							info.ValidRelationships,
							a.TraitOrDefault<MindControllable>() != null,
							info.RequireMindControllable,
							a.GetEnabledTargetTypes(),
							info.ImmuneTargetTypes))
					.ToArray();

				foreach (var victim in targets)
				{
					var mc = victim.TraitOrDefault<MindControllable>();
					if (mc != null)
						mc.SetPermanentMindControl(victim, owner);
					else
					{
						victim.CancelActivity();
						victim.ChangeOwner(owner);
					}
				}
			}

			if (info.Deferment <= 0)
				self.World.AddFrameEndTask(Strike);
			else
				self.World.AddFrameEndTask(w => w.Add(new DelayedAction(info.Deferment, () => Strike(w))));
		}
	}
}
