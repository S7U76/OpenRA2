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
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.Render
{
	[Desc("Pulses actor lighting while Iron Curtain or Force Shield protection is active.")]
	public sealed class WithIronCurtainLightingInfo : ConditionalTraitInfo
	{
		[Desc("Condition whose timer drives the pulse sequence.")]
		public readonly string Condition = "invulnerability";

		[Desc("RGB multiplier applied on top of the intensity pulse (1,1,1 for Iron Curtain, blue tint for Force Shield).")]
		public readonly float3 ColorMultiplier = float3.Ones;

		public override object Create(ActorInitializer init) => new WithIronCurtainLighting(this);
	}

	public sealed class WithIronCurtainLighting : ConditionalTrait<WithIronCurtainLightingInfo>, IRenderModifier, IConditionTimerWatcher
	{
		int frame;
		int stage;
		int stageEnd;

		public WithIronCurtainLighting(WithIronCurtainLightingInfo info)
			: base(info) { }

		string IConditionTimerWatcher.Condition => Info.Condition;

		void IConditionTimerWatcher.Update(int duration, int remaining)
		{
			// The mod runs 25 ticks for every 30 original simulation frames at its reference speed.
			var currentFrame = (duration - remaining) * 6 / 5;
			if (stage == 0 || currentFrame < frame)
			{
				stage = 1;
				stageEnd = 6;
			}

			frame = currentFrame;
			var framesLeft = remaining * 6 / 5;

			// Yuri's Revenge controls the pulse and the final 30 frames.
			while (frame >= stageEnd && stage != 6 && stage < 10)
			{
				var next = stage switch
				{
					1 => (2, 4),
					2 => (3, Game.CosmeticRandom.Next(15, 26)),
					3 => (4, 8),
					4 => (5, 16),
					5 => framesLeft >= 54 ? (4, 8) : (6, 0),
					7 => (8, 4),
					8 => (9, 20),
					_ => (10, 0)
				};

				stage = next.Item1;
				stageEnd += next.Item2;
			}

			if (stage == 6 && framesLeft <= 30)
			{
				stage = 7;
				stageEnd = frame + 6;
			}
		}

		protected override void TraitDisabled(Actor self)
		{
			frame = stage = stageEnd = 0;
		}

		IEnumerable<IRenderable> IRenderModifier.ModifyRender(Actor self, WorldRenderer wr, IEnumerable<IRenderable> renderables)
		{
			if (IsTraitDisabled)
				return renderables;

			// IronCurtainColor=0 selects ColorAdd.None (0,0,0). The visible effect is the
			// intensity multiplier in classic YR, in units of 1/256.
			var left = stageEnd - frame;
			var intensity = stage switch
			{
				1 => (12 - left) * 256 / 6,
				2 or 8 => 512,
				3 => (461 * left + 1020) / 20,
				4 => (1024 - 77 * left) / 8,
				5 => (77 * left + 816) / 16,
				6 => 51,
				7 => (3072 - 461 * left) / 6,
				9 => (left + 20) * 256 / 20,
				_ => 256
			};

			return ApplyLighting(renderables, Math.Min(intensity / 256f, 2f) * Info.ColorMultiplier);
		}

		static IEnumerable<IRenderable> ApplyLighting(IEnumerable<IRenderable> renderables, float3 tintMultiplier)
		{
			foreach (var renderable in renderables)
				yield return !renderable.IsDecoration && renderable is IModifyableRenderable r
					? r.WithTint(tintMultiplier * r.Tint, r.TintModifiers)
					: renderable;
		}

		IEnumerable<Rectangle> IRenderModifier.ModifyScreenBounds(Actor self, WorldRenderer wr, IEnumerable<Rectangle> bounds) => bounds;
	}
}
