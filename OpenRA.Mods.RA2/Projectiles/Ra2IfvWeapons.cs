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

using OpenRA.GameRules;
using OpenRA.Mods.Common.Effects;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Projectiles
{
	public sealed class Ra2IfvSuicideInfo : IProjectileInfo
	{
		public IProjectile Create(ProjectileArgs args)
		{
			// kills the vehicle directly. Its death dispatches CRNuke.
			args.SourceActor.Kill(args.SourceActor);
			return null;
		}
	}

	public sealed class Ra2IfvPsiPulseInfo : IProjectileInfo
	{
		public IProjectile Create(ProjectileArgs args)
		{
			// spawns RING1 at the firing point and (AreaFire=yes) detonates at the vehicle's own center.
			var source = args.SourceActor;
			var offset = args.Source - source.CenterPosition;
			source.World.Add(new SpriteEffect(() => source.CenterPosition + offset, () => WAngle.Zero,
				source.World, "explosion", "ifv_psi_wave", "effect"));
			args.Weapon.Impact(Target.FromPos(source.CenterPosition), new WarheadArgs(args));
			return null;
		}
	}
}
