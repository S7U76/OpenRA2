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
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Draws an arc between a mindcontroller actor and all its victims",
		"or an actively mindcontrolled actor and it's controller.")]
	public class WithMindControlArcInfo : TraitInfo
	{
		[Desc("Color of the arc.")]
		public readonly Color Color = Color.Red;

		public readonly bool UsePlayerColor = false;

		public readonly int Transparency = 255;

		[Desc("Relative offset from the mind controller's center position where the arc starts.")]
		public readonly WVec Offset = new(0, 0, 0);

		[Desc("Relative offset from the mind-controlled target's center position where the arc ends.")]
		public readonly WVec TargetOffset = new(0, 0, 512);

		[Desc("The angle of the arc.")]
		public readonly WAngle Angle = new(64);

		[Desc("The width of the arc (legacy).")]
		public readonly WDist Width = new(43);

		[Desc("Prism-style additive glow thickness in pixels.")]
		public readonly int Thickness = 2;

		[Desc("Boost core brightness like a supported Prism beam.")]
		public readonly bool Supported = true;

		[Desc("Controls how fine-grained the resulting arc should be.")]
		public readonly int QuantizedSegments = 20;

		[Desc("Equivalent to sequence ZOffset. Controls Z sorting.")]
		public readonly int ZOffset = 0;

		public override object Create(ActorInitializer init) { return new WithMindControlArc(this); }
	}

	public class WithMindControlArc : IRenderAboveShroudWhenSelected, INotifySelected, INotifyCreated
	{
		readonly WithMindControlArcInfo info;
		MindController mindController;
		MindControllable mindControllable;

		public WithMindControlArc(WithMindControlArcInfo info)
		{
			this.info = info;
		}

		void INotifyCreated.Created(Actor self)
		{
			mindController = self.TraitOrDefault<MindController>();
			mindControllable = self.TraitOrDefault<MindControllable>();
		}

		void INotifySelected.Selected(Actor a) { }

		IEnumerable<IRenderable> IRenderAboveShroudWhenSelected.RenderAboveShroud(Actor self, WorldRenderer wr)
		{
			var color = Color.FromArgb(info.Transparency, info.UsePlayerColor ? self.Owner.Color : info.Color);
			var outerHalf = Math.Max(1.2f, info.Thickness * 0.95f);
			var coreHalf = Math.Max(0.55f, info.Thickness * 0.4f);
			var intensity = info.Transparency / 255f;

			if (mindController != null)
			{
				foreach (var s in mindController.Slaves)
				{
					if (s == null || s.IsDead || !s.IsInWorld || s.Disposed)
						continue;

					yield return new Ra2SmoothArcRenderable(
						self.CenterPosition + info.Offset,
						s.CenterPosition + info.TargetOffset,
						info.Angle, info.QuantizedSegments, color, outerHalf, coreHalf, intensity,
						info.ZOffset, WDist.Zero, aboveShroud: true);
				}

				yield break;
			}

			if (mindControllable == null || mindControllable.Master == null
				|| mindControllable.Master.IsDead || !mindControllable.Master.IsInWorld || mindControllable.Master.Disposed)
				yield break;

			// Avoid drawing the same link twice when both master and slave are selected together.
			if (self.World.Selection.Contains(mindControllable.Master))
				yield break;

			var masterArc = mindControllable.Master.Info.TraitInfoOrDefault<WithMindControlArcInfo>();
			var masterOffset = masterArc?.Offset ?? info.Offset;
			var masterColor = Color.FromArgb(info.Transparency, info.UsePlayerColor ? mindControllable.Master.Owner.Color : info.Color);

			yield return new Ra2SmoothArcRenderable(
				mindControllable.Master.CenterPosition + masterOffset,
				self.CenterPosition + info.TargetOffset,
				info.Angle, info.QuantizedSegments, masterColor, outerHalf, coreHalf, intensity,
				info.ZOffset, WDist.Zero, aboveShroud: true);
		}

		bool IRenderAboveShroudWhenSelected.SpatiallyPartitionable => false;
	}
}
