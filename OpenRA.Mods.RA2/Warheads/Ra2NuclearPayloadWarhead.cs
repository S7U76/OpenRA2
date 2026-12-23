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

using System.Collections.Generic;
using OpenRA.Effects;
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Warheads
{
	public sealed class Ra2NuclearPayloadWarhead : Warhead, IRulesetLoaded<WeaponInfo>
	{
		[WeaponReference]
		public readonly string Weapon = "Ra2AtomicDetonation";
		WeaponInfo detonation;

		void IRulesetLoaded<WeaponInfo>.RulesetLoaded(Ruleset rules, WeaponInfo info)
		{
			if (!rules.Weapons.TryGetValue(Weapon.ToLowerInvariant(), out detonation))
				throw new YamlException($"Unknown nuclear detonation weapon: {Weapon}.");
		}

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (target.Type == TargetType.Invalid) return;
			var world = args.SourceActor.World;
			var position = target.CenterPosition;
			var ball = new Ra2SuperweaponAnimation(world, position, "nuke_ball", "effect", 20, 1);
			var pending = new PendingDetonation(detonation, position, new WarheadArgs(args), ball);
			Game.Sound.Play(SoundType.World, "snukintr.wav", position);
			// Bullet observes completion before the following animation update, as in Logic's order.
			world.AddFrameEndTask(w => { w.Add(pending); w.Add(ball); w.Add(new DelayedAction(19, () => Ra2ImpactSmudgeWarhead.PlaceNuclearCrater(w, position))); });
		}

		sealed class PendingDetonation : IEffect
		{
			readonly WeaponInfo weapon;
			readonly WPos position;
			readonly WarheadArgs args;
			readonly Ra2SuperweaponAnimation ball;
			bool fired;
			public PendingDetonation(WeaponInfo weapon, WPos position, WarheadArgs args, Ra2SuperweaponAnimation ball)
			{ this.weapon = weapon; this.position = position; this.args = args; this.ball = ball; }
			public void Tick(World world)
			{
				if (fired || !ball.Done) return;
				fired = true;
				var target = Target.FromPos(position);
				weapon.Impact(target, new WarheadArgs(args) { Weapon = weapon, WeaponTarget = target });
				world.WorldActor.Trait<Ra2NuclearRadiation>().Add(position);
				world.WorldActor.Trait<Ra2RadiationLight>().Add(position, 500, 2688);
				world.AddFrameEndTask(w => w.Remove(this));
			}
			public IEnumerable<IRenderable> Render(WorldRenderer wr) => SpriteRenderable.None;
		}
	}

	public sealed class Ra2NuclearExplosionWarhead : Warhead
	{
		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (target.Type == TargetType.Invalid) return;
			var world = args.SourceActor.World;
			var position = target.CenterPosition;
			var explosion = new Ra2SuperweaponAnimation(world, position, "nuke_explosion", "effect", 39, 2);
			Game.Sound.Play(SoundType.World, "snukexpl.wav", position);
			world.AddFrameEndTask(w => w.Add(explosion));
		}
	}
}
