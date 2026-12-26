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
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits.Render
{
	public interface IRenderActorPreviewSpritesInfo : ITraitInfoInterface
	{
		IEnumerable<IActorPreview> RenderPreviewSprites(ActorPreviewInitializer init, string image, int facings, PaletteReference p);
	}

	[Desc("Render trait fundament that won't work without additional With* render traits.")]
	public class RenderSpritesInfo : TraitInfo, IRenderActorPreviewInfo
	{
		[Desc("The sequence name that defines the actor sprites. Defaults to the actor name.")]
		public readonly string Image = null;

		[Desc("A dictionary of faction-specific image overrides.")]
		public readonly Dictionary<string, string> FactionImages = null;

		[PaletteReference]
		[Desc("Custom palette name")]
		public readonly string Palette = null;

		[PaletteReference(true)]
		[Desc("Custom PlayerColorPalette: BaseName")]
		public readonly string PlayerPalette = "player";

		public override object Create(ActorInitializer init) { return new RenderSprites(init, this); }

		public IEnumerable<IActorPreview> RenderPreview(ActorPreviewInitializer init)
		{
			var sequences = init.World.Map.Sequences;
			var faction = init.GetValue<FactionInit, string>(this);
			var ownerName = init.Get<OwnerInit>().InternalName;
			var image = GetImage(init.Actor, faction);
			var palette = init.WorldRenderer.Palette(Palette ?? PlayerPalette + ownerName);

			var facings = 0;
			var body = init.Actor.TraitInfoOrDefault<BodyOrientationInfo>();
			if (body != null)
			{
				facings = body.QuantizedFacings;

				if (facings == -1)
				{
					var qbo = init.Actor.TraitInfoOrDefault<IQuantizeBodyOrientationInfo>();
					facings = qbo?.QuantizedBodyFacings(init.Actor, sequences, faction) ?? 1;
				}
			}

			foreach (var spi in init.Actor.TraitInfos<IRenderActorPreviewSpritesInfo>())
				foreach (var preview in spi.RenderPreviewSprites(init, image, facings, palette))
					yield return preview;
		}

		public string GetImage(ActorInfo actor, string faction)
		{
			if (FactionImages != null && !string.IsNullOrEmpty(faction) && FactionImages.TryGetValue(faction, out var factionImage))
				return factionImage.ToLowerInvariant();

			return (Image ?? actor.Name).ToLowerInvariant();
		}
	}

	public class RenderSprites : IRender, IBodyMouseBounds, IActiveTick, INotifyOwnerChanged, INotifyEffectiveOwnerChanged, IActorPreviewInitModifier
	{
		static readonly (DamageState DamageState, string Prefix)[] DamagePrefixes =
		{
			(DamageState.Critical, "critical-"),
			(DamageState.Heavy, "damaged-"),
			(DamageState.Medium, "scratched-"),
			(DamageState.Light, "scuffed-")
		};

		sealed class AnimationWrapper
		{
			public readonly AnimationWithOffset Animation;
			public readonly string Palette;
			public readonly bool IsPlayerPalette;
			public readonly bool IsBody;
			public PaletteReference PaletteReference { get; private set; }

			bool initialized;
			bool cachedVisible;
			WVec cachedOffset;
			ISpriteSequence cachedSequence;
			Sprite cachedImage;

			public AnimationWrapper(AnimationWithOffset animation, string palette, bool isPlayerPalette, bool isBody)
			{
				Animation = animation;
				Palette = palette;
				IsPlayerPalette = isPlayerPalette;
				IsBody = isBody;
			}

			public void CachePalette(WorldRenderer wr, Player owner)
			{
				PaletteReference = wr.Palette(IsPlayerPalette ? Palette + owner.InternalName : Palette);
			}

			public void OwnerChanged()
			{
				// Update the palette reference next time we draw
				if (IsPlayerPalette)
					PaletteReference = null;
			}

			public bool IsVisible => Animation.DisableFunc == null || !Animation.DisableFunc();

			public bool Tick(bool trackBody)
			{
				var anim = Animation.Animation;
				var sequence = anim.CurrentSequence;
				var isStatic = anim.IsStatic;
				if (initialized && isStatic)
				{
					var staticVisible = IsVisible;
					if (!staticVisible && !cachedVisible && sequence == cachedSequence)
						return false;

					if (staticVisible == cachedVisible && Animation.OffsetFunc == null && (!trackBody || !IsBody) && sequence == cachedSequence)
						return false;
				}

				// Tick the animation
				if (!isStatic)
					anim.Tick();

				// Return to the caller whether the renderable position or size has changed
				var visible = IsVisible;
				var offset = Animation.OffsetFunc?.Invoke() ?? WVec.Zero;
				sequence = anim.CurrentSequence;

				var image = trackBody && IsBody && visible && sequence != null ? anim.Image : null;
				var updated = !initialized || visible != cachedVisible || offset != cachedOffset || sequence != cachedSequence || image != cachedImage;
				initialized = true;
				cachedImage = image;
				cachedVisible = visible;
				cachedOffset = offset;
				cachedSequence = sequence;

				return updated;
			}
		}

		public readonly RenderSpritesInfo Info;
		readonly Actor self;
		readonly string faction;
		readonly bool trackBody;
		readonly List<AnimationWrapper> anims = new();
		string cachedImage;

		public static Func<WAngle> MakeFacingFunc(Actor self)
		{
			var facing = self.TraitOrDefault<IFacing>();
			if (facing == null)
				return () => WAngle.Zero;

			return () => facing.Facing;
		}

		public RenderSprites(ActorInitializer init, RenderSpritesInfo info)
		{
			self = init.Self;
			Info = info;
			trackBody = init.Self.Info.TraitInfos<InteractableInfo>().Any(i => i.UseBodyBounds);
			faction = init.GetValue<FactionInit, string>(init.Self.Owner.Faction.InternalName);
		}

		public string GetImage(Actor self)
		{
			if (cachedImage != null)
				return cachedImage;

			return cachedImage = Info.GetImage(self.Info, faction);
		}

		public void UpdatePalette()
		{
			foreach (var anim in anims)
				anim.OwnerChanged();
		}

		public virtual void OnOwnerChanged(Actor self, Player oldOwner, Player newOwner) { UpdatePalette(); }
		public void OnEffectiveOwnerChanged(Actor self, Player oldEffectiveOwner, Player newEffectiveOwner) { UpdatePalette(); }

		public virtual IEnumerable<IRenderable> Render(Actor self, WorldRenderer wr)
		{
			foreach (var a in anims)
			{
				if (!a.IsVisible)
					continue;

				if (a.PaletteReference == null)
				{
					var owner = self.EffectiveOwner != null && self.EffectiveOwner.Disguised ? self.EffectiveOwner.Owner : self.Owner;
					a.CachePalette(wr, owner);
				}

				var (image, shadow) = a.Animation.RenderImageAndShadow(self, a.PaletteReference);
				if (shadow != null)
					yield return shadow;

				yield return image;
			}
		}

		public virtual IEnumerable<Rectangle> ScreenBounds(Actor self, WorldRenderer wr)
		{
			foreach (var a in anims)
				if (a.IsVisible)
					yield return a.Animation.ScreenBounds(self, wr);
		}

		Rectangle IBodyMouseBounds.BodyMouseBounds(Actor self, WorldRenderer wr)
		{
			var bounds = Rectangle.Empty;
			foreach (var a in anims)
			{
				var animation = a.Animation.Animation;
				if (!a.IsBody || !a.IsVisible || animation.CurrentSequence == null)
					continue;

				var image = animation.Image;
				var content = image.ContentBounds;
				if (content.IsEmpty)
					continue;

				var scale = animation.CurrentSequence.Scale;
				var center = wr.ScreenPxPosition(self.CenterPosition) + wr.ScreenPxOffset(a.Animation.OffsetFunc?.Invoke() ?? WVec.Zero);
				var origin = new float2(center.X - (int)(image.Size.X * scale / 2), center.Y - (int)(image.Size.Y * scale / 2))
					+ scale * image.Offset.XY;
				var rect = Rectangle.FromLTRB(
					(int)Math.Floor(origin.X + content.Left * scale), (int)Math.Floor(origin.Y + content.Top * scale),
					(int)Math.Ceiling(origin.X + content.Right * scale), (int)Math.Ceiling(origin.Y + content.Bottom * scale));
				bounds = bounds.IsEmpty ? rect : Rectangle.Union(bounds, rect);
			}

			return bounds;
		}

		void IActiveTick.ActiveTick(Actor self)
		{
			Tick(self);
		}

		protected virtual void Tick(Actor self)
		{
			if (anims.Count == 0)
				return;

			var updated = false;
			for (var i = 0; i < anims.Count; i++)
			{
				var anim = anims[i];
				updated |= anim.Tick(trackBody);
				if (i < anims.Count && anims[i] != anim)
				{
					var newIndex = anims.IndexOf(anim);
					i = newIndex >= 0 ? newIndex : i - 1;
				}
			}

			if (updated)
				self.World.ScreenMap.AddOrUpdate(self);
		}

		public void Add(AnimationWithOffset anim, string palette = null, bool isPlayerPalette = false, bool isBody = false)
		{
			// Use defaults
			if (palette == null)
			{
				palette = Info.Palette ?? Info.PlayerPalette;
				isPlayerPalette = Info.Palette == null;
			}

			anims.Add(new AnimationWrapper(anim, palette, isPlayerPalette, isBody));
			if (anims.Count == 1)
				self.World.AddActiveTick(self, this);
		}

		public void Remove(AnimationWithOffset anim)
		{
			anims.RemoveAll(a => a.Animation == anim);
			if (anims.Count == 0)
				self.World.RemoveActiveTick(this);
		}

		public static string UnnormalizeSequence(string sequence)
		{
			// Remove existing damage prefix
			foreach (var s in DamagePrefixes)
			{
				if (sequence.StartsWith(s.Prefix, StringComparison.Ordinal))
				{
					sequence = sequence[s.Prefix.Length..];
					break;
				}
			}

			return sequence;
		}

		public static string NormalizeSequence(Animation anim, DamageState state, string sequence)
		{
			// Remove any existing damage prefix
			sequence = UnnormalizeSequence(sequence);

			foreach (var s in DamagePrefixes)
				if (state >= s.DamageState && anim.HasSequence(s.Prefix + sequence))
					return s.Prefix + sequence;

			return sequence;
		}

		// Required by WithSpriteBody and WithInfantryBody
		public int2 AutoSelectionSize()
		{
			return AutoRenderSize();
		}

		// Required by WithSpriteBody and WithInfantryBody
		public int2 AutoRenderSize()
		{
			return anims.Where(b => b.IsVisible
				&& b.Animation.Animation.CurrentSequence != null)
					.Select(a => (a.Animation.Animation.Image.Size.XY * a.Animation.Animation.CurrentSequence.Scale).ToInt2())
					.FirstOrDefault();
		}

		void IActorPreviewInitModifier.ModifyActorPreviewInit(Actor self, TypeDictionary inits)
		{
			if (!inits.Contains<FactionInit>())
				inits.Add(new FactionInit(faction));
		}
	}
}
