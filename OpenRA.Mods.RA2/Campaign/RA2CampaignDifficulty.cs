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

using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Campaign
{
	[Desc("Applies original RA2 1.006 Easy/Normal/Difficult Armor, ROF, Firepower, Speed, Cost, and BuildTime modifiers " +
		"exclusively on campaign maps via campaign-rules.yaml. Zero effect in Skirmish/Multiplayer.")]
	public sealed class RA2CampaignDifficultyInfo : TraitInfo, IProductionTimeModifierInfo, IProductionCostModifierInfo
	{
		public override object Create(ActorInitializer init) => new RA2CampaignDifficulty(init.Self);

		int IProductionTimeModifierInfo.GetProductionTimeModifier(TechTree techTree, string queue)
		{
			var engine = techTree.Owner.World.WorldActor.TraitOrDefault<RA2CampaignEngine>();
			return engine != null ? engine.GetBuildTimeModifierPercent(techTree.Owner) : 100;
		}

		int IProductionCostModifierInfo.GetProductionCostModifier(TechTree techTree, string queue)
		{
			var engine = techTree.Owner.World.WorldActor.TraitOrDefault<RA2CampaignEngine>();
			return engine != null ? engine.GetCostModifierPercent(techTree.Owner) : 100;
		}
	}

	public sealed class RA2CampaignDifficulty : IDamageModifier, IReloadModifier, IFirepowerModifier, ISpeedModifier
	{
		readonly Actor self;
		readonly RA2CampaignEngine engine;
		readonly bool isAircraft;

		public RA2CampaignDifficulty(Actor self)
		{
			this.self = self;
			engine = self.World.WorldActor?.TraitOrDefault<RA2CampaignEngine>();
			isAircraft = self.Info.HasTraitInfo<AircraftInfo>();
		}

		int IDamageModifier.GetDamageModifier(Actor attacker, Damage damage)
		{
			return engine != null ? engine.GetDamageModifierPercent(self.Owner) : 100;
		}

		int IReloadModifier.GetReloadModifier()
		{
			return engine != null ? engine.GetReloadModifierPercent(self.Owner) : 100;
		}

		int IFirepowerModifier.GetFirepowerModifier()
		{
			return engine != null ? engine.GetFirepowerModifierPercent(self.Owner) : 100;
		}

		int ISpeedModifier.GetSpeedModifier()
		{
			return engine != null ? engine.GetSpeedModifierPercent(self.Owner, isAircraft) : 100;
		}
	}
}
