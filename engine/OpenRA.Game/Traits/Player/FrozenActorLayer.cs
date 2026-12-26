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
using OpenRA.Primitives;

namespace OpenRA.Traits
{
	public interface ICreatesFrozenActors
	{
		void OnVisibilityChanged(FrozenActor frozen);
		void RefreshFrozenRenderables(WorldRenderer wr, FrozenActor frozen) { }
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("Required for FrozenUnderFog to work. Attach this to the player actor.")]
	public class FrozenActorLayerInfo : TraitInfo, Requires<ShroudInfo>
	{
		[Desc("Size of partition bins (cells)")]
		public readonly int BinSize = 10;

		public override object Create(ActorInitializer init) { return new FrozenActorLayer(init.Self, this); }
	}

	public class FrozenActor
	{
		public readonly PPos[] Footprint;
		public readonly WPos CenterPosition;
		readonly Actor actor;
		readonly ICreatesFrozenActors frozenTrait;
		readonly Shroud shroud;
		readonly List<WPos> targetablePositions = new();

		public Player Viewer { get; }
		public Player Owner { get; private set; }
		public BitSet<TargetableType> TargetTypes { get; private set; }
		public IEnumerable<WPos> TargetablePositions => targetablePositions;
		public bool HasSimpleCenterTargetablePosition => targetablePositions.Count == 1 && targetablePositions[0] == CenterPosition;

		public bool IsAnyTargetablePositionInRange(WPos origin, WDist range)
		{
			var rangeSq = range.LengthSquared;
			var count = targetablePositions.Count;
			for (var i = 0; i < count; i++)
				if ((targetablePositions[i] - origin).HorizontalLengthSquared <= rangeSq)
					return true;

			return false;
		}

		public WPos ClosestTargetablePosition(WPos origin)
		{
			var count = targetablePositions.Count;
			if (count == 0)
				return WPos.Zero;

			var bestPos = targetablePositions[0];
			var bestDistSq = (bestPos - origin).LengthSquared;
			for (var i = 1; i < count; i++)
			{
				var p = targetablePositions[i];
				var distSq = (p - origin).LengthSquared;
				if (distSq < bestDistSq)
				{
					bestDistSq = distSq;
					bestPos = p;
				}
			}

			return bestPos;
		}

		internal WPos[] CopyTargetablePositions()
		{
			return targetablePositions.ToArray();
		}

		public ITooltipInfo TooltipInfo { get; private set; }
		public Player TooltipOwner { get; private set; }
		readonly ITooltip[] tooltips;

		public int HP { get; private set; }
		public DamageState DamageState { get; private set; }
		readonly IHealth health;

		readonly IVisibilityModifier[] visibilityModifiers;

		// The Visible flag is tied directly to the actor visibility under the fog.
		// If Visible is true, the actor is made invisible (via FrozenUnderFog/IDefaultVisibility)
		// and this FrozenActor is rendered instead.
		// The Hidden flag covers the edge case that occurs when the backing actor was last "seen"
		// but not actually visible because a visibility modifier hid the actor. Setting Visible to
		// true when the actor is hidden under the fog would leak the actors position via the
		// tooltips and AutoTargetability, and keeping Visible as false would cause the actor to be
		// rendered under the fog.
		public bool Visible { get; private set; } = true;
		public bool Hidden { get; private set; } = false;

		public bool Shrouded { get; private set; }
		internal FrozenActorLayer Layer;
		bool needRenderables;
		public bool NeedRenderables
		{
			get => needRenderables;
			set
			{
				needRenderables = value;
				if (value)
					Layer?.MarkNeedRenderables(this);
			}
		}
		public IRenderable[] Renderables = NoRenderables;
		public Rectangle[] ScreenBounds = NoBounds;

		public Polygon MouseBounds = Polygon.Empty;

		static readonly IRenderable[] NoRenderables = Array.Empty<IRenderable>();
		static readonly Rectangle[] NoBounds = Array.Empty<Rectangle>();

		int flashTicks;
		TintModifiers flashModifiers;
		float3 flashTint;
		float? flashAlpha;

		public FrozenActor(Actor actor, ICreatesFrozenActors frozenTrait, PPos[] footprint, Player viewer, bool startsRevealed)
		{
			this.actor = actor;
			this.frozenTrait = frozenTrait;
			Viewer = viewer;
			shroud = viewer.Shroud;
			NeedRenderables = startsRevealed;

			// Consider all cells inside the map area (ignoring the current map bounds)
			Footprint = footprint
				.Where(m => shroud.Contains(m))
				.ToArray();

			if (Footprint.Length == 0)
				throw new ArgumentException("This frozen actor has no footprint.\n" +
					$"Actor Name: {actor.Info.Name}\n" +
					$"Actor Location: {actor.Location}\n" +
					$"Input footprint: [{footprint.Select(p => p.ToString()).JoinWith("|")}]\n" +
					$"Input footprint (after shroud.Contains): [{footprint.Select(p => shroud.Contains(p).ToString()).JoinWith("|")}]");

			CenterPosition = actor.CenterPosition;

			tooltips = actor.TraitsImplementing<ITooltip>().ToArray();
			health = actor.TraitOrDefault<IHealth>();
			visibilityModifiers = actor.TraitsImplementing<IVisibilityModifier>().ToArray();

			UpdateVisibility();
		}

		public uint ID => actor.ActorID;
		public bool IsValid => Owner != null;
		public ActorInfo Info => actor.Info;
		public Actor Actor => !actor.IsDead ? actor : null;

		public void RefreshState()
		{
			Owner = actor.Owner;
			TargetTypes = actor.GetEnabledTargetTypes();
			targetablePositions.Clear();
			targetablePositions.AddRange(actor.GetTargetablePositions());

			if (health != null)
			{
				HP = health.HP;
				DamageState = health.DamageState;
			}

			var tooltip = tooltips.FirstEnabledTraitOrDefault();
			if (tooltip != null)
			{
				TooltipInfo = tooltip.TooltipInfo;
				TooltipOwner = tooltip.Owner;
			}
		}

		public void RefreshHidden()
		{
			Hidden = false;
			foreach (var visibilityModifier in visibilityModifiers)
			{
				if (!visibilityModifier.IsVisible(actor, Viewer))
				{
					Hidden = true;
					break;
				}
			}
		}

		public bool Tick()
		{
			if (flashTicks > 0)
				flashTicks--;

			return flashTicks > 0;
		}

		internal void RefreshRenderables(WorldRenderer wr)
		{
			if (needRenderables && !actor.IsDead && !actor.Disposed)
				frozenTrait.RefreshFrozenRenderables(wr, this);
			else
				needRenderables = false;
		}

		public void UpdateVisibility()
		{
			var wasVisible = Visible;
			Shrouded = true;
			Visible = true;

			// PERF: Avoid LINQ.
			foreach (var puv in Footprint)
			{
				var cv = shroud.GetVisibility(puv);
				if (cv.HasFlag(Shroud.CellVisibility.Visible))
				{
					Visible = false;
					Shrouded = false;
					break;
				}

				if (Shrouded && cv.HasFlag(Shroud.CellVisibility.Explored))
					Shrouded = false;
			}

			// Force the backing trait to update so other actors can't
			// query inconsistent state (both hidden or both visible)
			if (Visible != wasVisible)
				frozenTrait.OnVisibilityChanged(this);

			NeedRenderables |= Visible && !wasVisible;
		}

		public void Invalidate()
		{
			Owner = null;
			Layer?.MarkDeadCheck(ID);
		}

		public void MarkDeadCheck()
		{
			Layer?.MarkDeadCheck(ID);
		}

		public void Flash(Color color, float alpha)
		{
			flashTicks = 5;
			flashModifiers = TintModifiers.ReplaceColor;
			flashTint = new float3(color.R, color.G, color.B) / 255f;
			flashAlpha = alpha;
			Layer?.MarkFlashing(this);
		}

		public void Flash(float3 tint)
		{
			flashTicks = 5;
			flashModifiers = TintModifiers.None;
			flashTint = tint;
			flashAlpha = null;
			Layer?.MarkFlashing(this);
		}

		public IEnumerable<IRenderable> Render()
		{
			if (Shrouded)
				return NoRenderables;

			if (flashTicks > 0 && flashTicks % 2 == 0)
			{
				return Renderables.Concat(Renderables.Where(r => !r.IsDecoration && r is IModifyableRenderable)
					.Select(r =>
					{
						var mr = (IModifyableRenderable)r;
						mr = mr.WithTint(flashTint, mr.TintModifiers | flashModifiers);
						if (flashAlpha.HasValue)
							mr = mr.WithAlpha(flashAlpha.Value);

						return mr;
					}));
			}

			return Renderables;
		}

		public bool HasRenderables => !Shrouded && Renderables.Length > 0;

		public override string ToString()
		{
			return $"{Info.Name} {ID}{(IsValid ? "" : " (invalid)")}";
		}
	}

	public class FrozenActorLayer : IRender, ITick, ITickRender, ISync
	{
		[Sync]
		public int VisibilityHash;

		[Sync]
		public int FrozenHash;

		int liveVisibilityHash;
		int liveFrozenHash;

		readonly int binSize;
		readonly World world;
		readonly Player owner;
		readonly Dictionary<uint, FrozenActor> frozenActorsById;
		readonly SpatiallyPartitioned<uint> partitionedFrozenActorIds;
		readonly HashSet<uint> dirtyFrozenActorIds = new();
		readonly HashSet<uint> deadCheckFrozenActorIds = new();
		readonly HashSet<FrozenActor> flashingActors = new();
		readonly List<FrozenActor> flashingToRemove = new();
		readonly HashSet<FrozenActor> frozenActorsToRemove = new();
		readonly HashSet<FrozenActor> pendingRenderables = new();

		public FrozenActorLayer(Actor self, FrozenActorLayerInfo info)
		{
			binSize = info.BinSize;
			world = self.World;
			owner = self.Owner;
			frozenActorsById = new Dictionary<uint, FrozenActor>();

			partitionedFrozenActorIds = new SpatiallyPartitioned<uint>(
				world.Map.MapSize.X, world.Map.MapSize.Y, binSize);

			self.Trait<Shroud>().OnShroudChanged += uv => dirtyFrozenActorIds.UnionWith(partitionedFrozenActorIds.At(new int2(uv.U, uv.V)));
			world.ActorRemoved += a =>
			{
				if (frozenActorsById.ContainsKey(a.ActorID))
					deadCheckFrozenActorIds.Add(a.ActorID);
			};
		}

		internal void MarkDeadCheck(uint actorId)
		{
			if (frozenActorsById.ContainsKey(actorId))
				deadCheckFrozenActorIds.Add(actorId);
		}

		internal void MarkFlashing(FrozenActor fa)
		{
			flashingActors.Add(fa);
		}

		internal void MarkNeedRenderables(FrozenActor fa)
		{
			pendingRenderables.Add(fa);
		}

		public void Add(FrozenActor fa)
		{
			fa.Layer = this;
			frozenActorsById.Add(fa.ID, fa);
			liveFrozenHash += (int)fa.ID;
			if (fa.Visible)
				liveVisibilityHash += (int)fa.ID;
			if (fa.NeedRenderables)
				pendingRenderables.Add(fa);
			world.ScreenMap.AddOrUpdate(owner, fa);
			partitionedFrozenActorIds.Add(fa.ID, FootprintBounds(fa));
		}

		public void Remove(FrozenActor fa)
		{
			partitionedFrozenActorIds.Remove(fa.ID);
			world.ScreenMap.Remove(owner, fa);
			if (frozenActorsById.Remove(fa.ID))
			{
				liveFrozenHash -= (int)fa.ID;
				if (fa.Visible)
					liveVisibilityHash -= (int)fa.ID;
			}
			flashingActors.Remove(fa);
			pendingRenderables.Remove(fa);
			fa.Layer = null;
		}

		static Rectangle FootprintBounds(FrozenActor fa)
		{
			var p1 = fa.Footprint[0];
			var minU = p1.U;
			var maxU = p1.U;
			var minV = p1.V;
			var maxV = p1.V;
			foreach (var p in fa.Footprint)
			{
				if (minU > p.U)
					minU = p.U;
				else if (maxU < p.U)
					maxU = p.U;

				if (minV > p.V)
					minV = p.V;
				else if (maxV < p.V)
					maxV = p.V;
			}

			return Rectangle.FromLTRB(minU, minV, maxU + 1, maxV + 1);
		}

		void ITick.Tick(Actor self)
		{
			if (flashingActors.Count > 0)
			{
				flashingToRemove.Clear();
				foreach (var fa in flashingActors)
					if (!fa.Tick())
						flashingToRemove.Add(fa);

				foreach (var fa in flashingToRemove)
					flashingActors.Remove(fa);
			}

			frozenActorsToRemove.Clear();
			if (dirtyFrozenActorIds.Count > 0)
			{
				foreach (var id in dirtyFrozenActorIds)
				{
					if (!frozenActorsById.TryGetValue(id, out var frozenActor))
						continue;

					var wasVisible = frozenActor.Visible;
					frozenActor.UpdateVisibility();
					if (frozenActor.Visible != wasVisible)
						liveVisibilityHash += frozenActor.Visible ? (int)id : -(int)id;

					if (!frozenActor.Visible && frozenActor.Actor == null)
						frozenActorsToRemove.Add(frozenActor);
				}

				dirtyFrozenActorIds.Clear();
			}

			if (deadCheckFrozenActorIds.Count > 0)
			{
				foreach (var id in deadCheckFrozenActorIds)
				{
					if (!frozenActorsById.TryGetValue(id, out var frozenActor))
						continue;

					if (!frozenActor.Visible && frozenActor.Actor == null)
						frozenActorsToRemove.Add(frozenActor);
				}

				deadCheckFrozenActorIds.Clear();
			}

			// Snapshot hashes before removing dead actors to match the original per-tick hash timing.
			FrozenHash = liveFrozenHash;
			VisibilityHash = liveVisibilityHash;

			if (frozenActorsToRemove.Count > 0)
			{
				foreach (var fa in frozenActorsToRemove)
					Remove(fa);
			}
		}

		void ITickRender.TickRender(WorldRenderer wr, Actor self)
		{
			if (pendingRenderables.Count == 0)
				return;

			foreach (var fa in pendingRenderables)
				fa.RefreshRenderables(wr);

			pendingRenderables.Clear();
		}

		public virtual IEnumerable<IRenderable> Render(Actor self, WorldRenderer wr)
		{
			return world.ScreenMap.RenderableFrozenActorsInBox(owner, wr.Viewport.TopLeft, wr.Viewport.BottomRight)
				.Where(f => f.Visible)
				.SelectMany(ff => ff.Render());
		}

		public IEnumerable<Rectangle> ScreenBounds(Actor self, WorldRenderer wr)
		{
			// Player-actor render traits don't require screen bounds
			yield break;
		}

		public bool HasFrozenActors => frozenActorsById.Count > 0;

		public FrozenActor FromID(uint id)
		{
			if (!frozenActorsById.TryGetValue(id, out var fa))
				return null;

			return fa;
		}

		public IEnumerable<FrozenActor> FrozenActorsInRegion(CellRegion region, bool onlyVisible = true)
		{
			var tl = region.TopLeft;
			var br = region.BottomRight;
			return partitionedFrozenActorIds.InBox(Rectangle.FromLTRB(tl.X, tl.Y, br.X, br.Y))
				.Select(FromID)
				.Where(fa => fa.IsValid && (!onlyVisible || fa.Visible));
		}

		public IEnumerable<FrozenActor> FrozenActorsInCircle(World world, WPos origin, WDist r, bool onlyVisible = true)
		{
			var centerCell = world.Map.CellContaining(origin);
			var cellRange = (r.Length + 1023) / 1024;
			var tl = centerCell - new CVec(cellRange, cellRange);
			var br = centerCell + new CVec(cellRange, cellRange);

			// Target ranges are calculated in 2D, so ignore height differences
			return partitionedFrozenActorIds.InBox(Rectangle.FromLTRB(tl.X, tl.Y, br.X, br.Y))
				.Select(FromID)
				.Where(fa => fa.IsValid &&
					(!onlyVisible || fa.Visible) &&
					(fa.CenterPosition - origin).HorizontalLengthSquared <= r.LengthSquared);
		}
	}
}
