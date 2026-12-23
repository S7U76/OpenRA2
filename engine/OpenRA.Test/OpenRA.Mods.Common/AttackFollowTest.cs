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

using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class AttackFollowTest
	{
		[TestCase(false)]
		[TestCase(true)]
		public void CancelledGroundForceFireReleasesTheTargetAndAutoTargetOverride(bool hadPreviousActorTarget)
		{
			var attack = new AttackFollow(null, new AttackTurretedInfo());
			if (hadPreviousActorTarget)
			{
				attack.SetRequestedTarget(Target.FromFrozenActor((FrozenActor)RuntimeHelpers.GetUninitializedObject(typeof(FrozenActor))));
				attack.ClearRequestedTarget();
			}

			var ground = Target.FromPos(new WPos(1024, 0, 0));
			attack.SetRequestedTarget(ground, true);
			Assert.That(attack.RequestedTarget, Is.EqualTo(ground));

			attack.ClearRequestedTarget();

			Assert.That(attack.RequestedTarget.Type, Is.EqualTo(TargetType.Invalid));
			Assert.That(attack.OpportunityTarget.Type, Is.EqualTo(TargetType.Invalid));
			Assert.That(((IOverrideAutoTarget)attack).TryGetAutoTargetOverride(null, out _), Is.False);
		}

		[TestCase(false, false)]
		[TestCase(false, true)]
		[TestCase(true, false)]
		[TestCase(true, true)]
		public void CancelledActorAttackKeepsPersistentTargeting(bool frozen, bool forceAttack)
		{
			var attack = new AttackFollow(null, new AttackTurretedInfo());
			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			typeof(Actor).GetProperty(nameof(Actor.IsInWorld)).SetValue(actor, true);
			var target = frozen
				? Target.FromFrozenActor((FrozenActor)RuntimeHelpers.GetUninitializedObject(typeof(FrozenActor)))
				: Target.FromActor(actor);
			Assert.That(target.Type, Is.EqualTo(frozen ? TargetType.FrozenActor : TargetType.Actor));
			attack.SetRequestedTarget(target, forceAttack);

			attack.ClearRequestedTarget();

			Assert.That(attack.RequestedTarget.Type, Is.EqualTo(TargetType.Invalid));
			Assert.That(attack.OpportunityTarget, Is.EqualTo(target));
			Assert.That(((IOverrideAutoTarget)attack).TryGetAutoTargetOverride(null, out var autoTarget), Is.True);
			Assert.That(autoTarget, Is.EqualTo(target));
		}
	}
}
