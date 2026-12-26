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
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public sealed class Ra2IvanBombInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new Ra2IvanBomb();
	}

	public sealed class Ra2IvanBomb : IActiveTick, INotifyKilled, IRenderAnnotations, ISync
	{
		// Classic RA2: store a frame deadline and expire strictly after it.
		const int Fuse = 450;
		const int Flicker = 8;

		[Sync]
		Actor planter;

		[Sync]
		int plantedAt;

		WeaponInfo detonation;

		internal bool TryPlant(Actor host, Actor source, WeaponInfo weapon)
		{
			if (planter != null || !host.IsInWorld || host.IsDead)
				return false;

			planter = source;
			plantedAt = host.World.WorldTick;
			detonation = weapon;
			host.World.AddActiveTick(host, this);
			return true;
		}

		void IActiveTick.ActiveTick(Actor self)
		{
			if (planter == null)
			{
				self.World.RemoveActiveTick(this);
				return;
			}

			if (self.IsInWorld && self.World.WorldTick > plantedAt + Fuse)
				Detonate(self);
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e) => Detonate(self);

		void Detonate(Actor self)
		{
			if (planter == null)
				return;

			var source = planter.Disposed ? planter.Owner.PlayerActor : planter;
			var weapon = detonation;
			planter = null;
			plantedAt = 0;
			detonation = null;
			self.World.RemoveActiveTick(this);

			if (self.IsInWorld)
				weapon.Impact(Target.FromPos(self.CenterPosition), source);
		}

		bool IRenderAnnotations.SpatiallyPartitionable => true;

		IEnumerable<IRenderable> IRenderAnnotations.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			if (planter == null || self.World.FogObscures(self))
				yield break;

			// Classic RA2: two frames per stage and a half-cell building offset.
			var frame = self.World.WorldTick;
			var image = Math.Min(11, 2 * ((frame - plantedAt) / (Fuse / 6)) + frame / Flicker % 2);
			var sprite = self.World.Map.Sequences.GetSequence("bombcurs", "idle").GetSprite(image);
			var offset = self.Info.HasTraitInfo<BuildingInfo>() ? new WVec(0, -724, 0) : WVec.Zero;
			yield return new SpriteRenderable(sprite, self.CenterPosition, offset, 0, wr.Palette("mouse"),
				1f, 1f, float3.Ones, TintModifiers.IgnoreWorldTint, true);
		}
	}
}
