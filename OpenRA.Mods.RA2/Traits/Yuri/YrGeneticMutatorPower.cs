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
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Yuri's Revenge Genetic Mutator superweapon: converts infantry in the target radius into mutated actors owned by the caster.")]
	public class YrGeneticMutatorPowerInfo : SupportPowerInfo
	{
		[ActorReference]
		[Desc("Actor type created for each mutated target.")]
		public readonly string MutatedActor = "brute";

		[Desc("Radius of the mutation wave.")]
		public readonly WDist Radius = WDist.FromCells(2);

		[Desc("Target types that can be mutated.")]
		public readonly BitSet<TargetableType> TargetTypes = new("Infantry");

		[Desc("Target types that are immune to mutation.")]
		public readonly BitSet<TargetableType> ImmuneTargetTypes = default;

		[Desc("Player relationships affected by the Genetic Mutator.")]
		public readonly PlayerRelationship ValidRelationships = PlayerRelationship.Ally | PlayerRelationship.Neutral | PlayerRelationship.Enemy;

		[Desc("Sound played at the target location when fired.")]
		public readonly string OnFireSound = null;

		[Desc("Optional sprite image played at the target when fired.")]
		public readonly string EffectImage = null;

		[SequenceReference(nameof(EffectImage), allowNullImage: true)]
		public readonly string EffectSequence = null;

		[PaletteReference]
		public readonly string EffectPalette = "effect";

		public override object Create(ActorInitializer init) => new YrGeneticMutatorPower(init.Self, this);
	}

	public class YrGeneticMutatorPower : SupportPower
	{
		readonly YrGeneticMutatorPowerInfo info;

		public YrGeneticMutatorPower(Actor self, YrGeneticMutatorPowerInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			self.World.OrderGenerator = new YrSelectSuperweaponTarget(order, manager, info, MouseButton.Left);
		}

		public static bool IsEligible(
			PlayerRelationship relationship,
			PlayerRelationship validRelationships,
			BitSet<TargetableType> actorTypes,
			BitSet<TargetableType> requiredTypes,
			BitSet<TargetableType> immuneTypes)
		{
			if (!validRelationships.HasRelationship(relationship))
				return false;

			if (!requiredTypes.IsEmpty && !actorTypes.Overlaps(requiredTypes))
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
			if (!string.IsNullOrEmpty(info.OnFireSound))
				Game.Sound.Play(SoundType.World, info.OnFireSound, targetPos);

			if (!string.IsNullOrEmpty(info.EffectImage) && !string.IsNullOrEmpty(info.EffectSequence))
				self.World.AddFrameEndTask(w => w.Add(new SpriteEffect(targetPos, w, info.EffectImage, info.EffectSequence, info.EffectPalette)));

			var mutatedType = info.MutatedActor.ToLowerInvariant();
			if (!self.World.Map.Rules.Actors.ContainsKey(mutatedType))
				return;

			var victims = self.World.FindActorsInCircle(targetPos, info.Radius)
				.Where(a => !a.IsDead && a.IsInWorld && !a.Disposed
					&& !string.Equals(a.Info.Name, mutatedType, System.StringComparison.OrdinalIgnoreCase)
					&& IsEligible(self.Owner.RelationshipWith(a.Owner), info.ValidRelationships, a.GetEnabledTargetTypes(), info.TargetTypes, info.ImmuneTargetTypes))
				.ToArray();

			if (victims.Length == 0)
				return;

			self.World.AddFrameEndTask(w =>
			{
				foreach (var victim in victims)
				{
					if (victim.IsDead || victim.Disposed || !victim.IsInWorld)
						continue;

					var cell = victim.Location;
					var facing = victim.TraitOrDefault<IFacing>()?.Facing ?? WAngle.Zero;
					var subCell = victim.TraitOrDefault<Mobile>()?.FromSubCell ?? SubCell.Any;

					var mc = victim.TraitOrDefault<MindControllable>();
					if (mc?.Master != null)
						mc.UnlinkMaster(victim, mc.Master);

					victim.Dispose();

					var td = new TypeDictionary
					{
						new OwnerInit(self.Owner),
						new LocationInit(cell),
						new SubCellInit(subCell),
						new FacingInit(facing)
					};

					w.CreateActor(mutatedType, td);
				}
			});
		}
	}

	sealed class YrSelectSuperweaponTarget : SelectGenericPowerTarget
	{
		readonly SupportPowerInfo info;

		public YrSelectSuperweaponTarget(string order, SupportPowerManager manager, SupportPowerInfo info, MouseButton button)
			: base(order, manager, info.Cursor, button)
		{
			this.info = info;
		}

		protected override IEnumerable<IRenderable> RenderAnnotations(WorldRenderer wr, World world)
		{
			if (info.TargetingCircleRadii != null)
				yield return NativeTargetingCirclesRenderable.AtMouse(wr, info.TargetingCircleRadii, world.LocalPlayer.Color);
		}
	}
}
