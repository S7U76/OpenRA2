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

using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Graphics;
using OpenRA.Primitives;

namespace OpenRA.Test
{
	[TestFixture]
	public class PerfOptimizationsTest
	{
		sealed class DummySequence : ISpriteSequence
		{
			public string Name => "idle";
			public int Start => 0;
			public int Length { get; }
			public int Stride => Length;
			public int Facings => 1;
			public int Tick => 40;
			public int ZOffset => 0;
			public int ShadowStart => -1;
			public int ShadowZOffset => 0;
			public int[] Frames => null;
			public Rectangle Bounds => Rectangle.Empty;
			public bool IgnoreWorldTint => false;
			public float Scale => 1f;
			public DummySequence(int length) { Length = length; }
			public void ResolveSprites(SpriteCache cache) { }
			public Sprite GetSprite(int frame) => null;
			public Sprite GetSprite(int frame, WAngle facing) => null;
			public (Sprite Sprite, WAngle Rotation) GetSpriteWithRotation(int frame, WAngle facing) => (null, WAngle.Zero);
			public Sprite GetShadow(int frame, WAngle facing) => null;
			public float GetAlpha(int frame) => 1f;
		}

		[Test]
		public void AnimationIsStaticForSingleFrameRepeatingAndDynamicForMultiFrame()
		{
			var anim = (Animation)RuntimeHelpers.GetUninitializedObject(typeof(Animation));
			var seqProp = typeof(Animation).GetProperty(nameof(Animation.CurrentSequence));
			var repeatingField = typeof(Animation).GetField("repeating", BindingFlags.Instance | BindingFlags.NonPublic);

			seqProp.SetValue(anim, new DummySequence(1));
			repeatingField.SetValue(anim, true);
			Assert.That(anim.IsStatic, Is.True);

			seqProp.SetValue(anim, new DummySequence(4));
			Assert.That(anim.IsStatic, Is.False);
		}
	}
}
