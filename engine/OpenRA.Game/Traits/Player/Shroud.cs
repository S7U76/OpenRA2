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
using System.Numerics;

namespace OpenRA.Traits
{
	[TraitLocation(SystemActors.Player | SystemActors.EditorPlayer)]
	[Desc("Required for shroud and fog visibility checks. Add this to the player actor.")]
	public class ShroudInfo : TraitInfo, ILobbyOptions
	{
		[TranslationReference]
		[Desc("Descriptive label for the fog checkbox in the lobby.")]
		public readonly string FogCheckboxLabel = "checkbox-fog-of-war.label";

		[TranslationReference]
		[Desc("Tooltip description for the fog checkbox in the lobby.")]
		public readonly string FogCheckboxDescription = "checkbox-fog-of-war.description";

		[Desc("Default value of the fog checkbox in the lobby.")]
		public readonly bool FogCheckboxEnabled = true;

		[Desc("Prevent the fog enabled state from being changed in the lobby.")]
		public readonly bool FogCheckboxLocked = false;

		[Desc("Whether to display the fog checkbox in the lobby.")]
		public readonly bool FogCheckboxVisible = true;

		[Desc("Display order for the fog checkbox in the lobby.")]
		public readonly int FogCheckboxDisplayOrder = 0;

		[TranslationReference]
		[Desc("Descriptive label for the explored map checkbox in the lobby.")]
		public readonly string ExploredMapCheckboxLabel = "checkbox-explored-map.label";

		[TranslationReference]
		[Desc("Tooltip description for the explored map checkbox in the lobby.")]
		public readonly string ExploredMapCheckboxDescription = "checkbox-explored-map.description";

		[Desc("Default value of the explore map checkbox in the lobby.")]
		public readonly bool ExploredMapCheckboxEnabled = false;

		[Desc("Prevent the explore map enabled state from being changed in the lobby.")]
		public readonly bool ExploredMapCheckboxLocked = false;

		[Desc("Whether to display the explore map checkbox in the lobby.")]
		public readonly bool ExploredMapCheckboxVisible = true;

		[Desc("Display order for the explore map checkbox in the lobby.")]
		public readonly int ExploredMapCheckboxDisplayOrder = 0;

		[Desc("Use Red Alert 2 1.006 shroud rules (Gap Generator erases exploration and stays shrouded when disabled unless SpySat is active; Sight_From center-point circle with MaxSight=10 and RevealByHeight=+3).")]
		public readonly bool Ra2ShroudBehavior = false;

		IEnumerable<LobbyOption> ILobbyOptions.LobbyOptions(MapPreview map)
		{
			yield return new LobbyBooleanOption(map, "explored", ExploredMapCheckboxLabel, ExploredMapCheckboxDescription,
				ExploredMapCheckboxVisible, ExploredMapCheckboxDisplayOrder, ExploredMapCheckboxEnabled, ExploredMapCheckboxLocked);
			yield return new LobbyBooleanOption(map, "fog", FogCheckboxLabel, FogCheckboxDescription,
				FogCheckboxVisible, FogCheckboxDisplayOrder, FogCheckboxEnabled, FogCheckboxLocked);
		}

		public override object Create(ActorInitializer init) { return new Shroud(init.Self, this); }
	}

	public class Shroud : ISync, INotifyCreated, ITick
	{
		public enum SourceType : byte { PassiveVisibility, Shroud, Visibility }
		public event Action<PPos> OnShroudChanged;
		public int RevealedCells { get; private set; }

		enum ShroudCellType : byte { Shroud, Fog, Visible }
		readonly struct ShroudSource
		{
			public readonly SourceType Type;
			public readonly PPos[] ProjectedCells;
			public readonly int[] PrevalidatedIndices;
			public readonly int Count;
			public readonly bool HasShroudCell;

			public ShroudSource(SourceType type, PPos[] projectedCells, int count, bool hasShroudCell)
			{
				Type = type;
				ProjectedCells = projectedCells;
				PrevalidatedIndices = null;
				Count = count;
				HasShroudCell = hasShroudCell;
			}

			public ShroudSource(SourceType type, int[] prevalidatedIndices, int count)
			{
				Type = type;
				ProjectedCells = null;
				PrevalidatedIndices = prevalidatedIndices;
				Count = count;
				HasShroudCell = count > 0;
			}
		}

		[ThreadStatic]
		static List<PPos> scratchRa2Cells;

		// Visible is not a super set of Explored. IsExplored may return false even if IsVisible returns true.
		[Flags]
		public enum CellVisibility : byte { Hidden = 0x0, Explored = 0x1, Visible = 0x2 }

		readonly ShroudInfo info;
		readonly Map map;

		// Individual shroud modifier sources (type and area)
		readonly Dictionary<object, ShroudSource> sources = new();

		// Per-cell count of each source type, used to resolve the final cell type
		readonly ProjectedCellLayer<short> passiveVisibleCount;
		readonly ProjectedCellLayer<short> visibleCount;
		readonly ProjectedCellLayer<short> generatedShroudCount;
		readonly ProjectedCellLayer<bool> explored;
		readonly ulong[] touched;
		bool anyCellTouched;
		bool anySourceTouched;

		// Per-cell cache of the resolved cell type (shroud/fog/visible)
		readonly ProjectedCellLayer<ShroudCellType> resolvedType;

		bool disabledChanged;
		[Sync]
		bool disabled;
		public bool Disabled
		{
			get => disabled;

			set
			{
				if (disabled == value)
					return;

				disabled = value;
				disabledChanged = true;
			}
		}

		bool fogEnabled;
		public bool FogEnabled => !Disabled && fogEnabled;
		public bool ExploreMapEnabled { get; private set; }
		public bool Ra2ShroudBehavior => info.Ra2ShroudBehavior;

		public bool HasPassiveVisibilitySource
		{
			get
			{
				foreach (var source in sources.Values)
					if (source.Type == SourceType.PassiveVisibility)
						return true;

				return false;
			}
		}

		public int Hash { get; private set; }

		// Enabled at runtime on first use
		bool shroudGenerationEnabled;
		bool passiveVisibilityEnabled;

		protected Shroud() { }

		public Shroud(Actor self, ShroudInfo info)
		{
			this.info = info;
			map = self.World.Map;

			passiveVisibleCount = new ProjectedCellLayer<short>(map);
			visibleCount = new ProjectedCellLayer<short>(map);
			generatedShroudCount = new ProjectedCellLayer<short>(map);
			explored = new ProjectedCellLayer<bool>(map);
			touched = new ulong[(explored.MaxIndex + 63) / 64];
			anyCellTouched = true;

			// Defaults to 0 = Shroud
			resolvedType = new ProjectedCellLayer<ShroudCellType>(map);
		}

		void INotifyCreated.Created(Actor self)
		{
			var gs = self.World.LobbyInfo.GlobalSettings;
			fogEnabled = gs.OptionOrDefault("fog", info.FogCheckboxEnabled);

			ExploreMapEnabled = gs.OptionOrDefault("explored", info.ExploredMapCheckboxEnabled);
			if (ExploreMapEnabled)
				self.World.AddFrameEndTask(w => ExploreAll());

			if (!fogEnabled && ExploreMapEnabled)
				RevealedCells = map.ProjectedCells.Length;
		}

		void ITick.Tick(Actor self)
		{
			if (!anyCellTouched && !anySourceTouched && !disabledChanged)
				return;

			var cellTouched = anyCellTouched;
			anyCellTouched = false;
			anySourceTouched = false;

			if (OnShroudChanged == null)
			{
				disabledChanged = false;
				return;
			}

			if (!cellTouched && !disabledChanged)
			{
				Hash = Sync.HashPlayer(self.Owner) + self.World.WorldTick;
				return;
			}

			var index = 0;
			var maxIndex = resolvedType.MaxIndex;
			while (index < maxIndex && !disabledChanged)
			{
				// Read the live bits in order: notifications can touch cells later in this tick.
				var wordIndex = index >> 6;
				var bits = touched[wordIndex] & (ulong.MaxValue << (index & 63));
				if (bits == 0)
				{
					index = (wordIndex + 1) << 6;
					continue;
				}

				index = (wordIndex << 6) + BitOperations.TrailingZeroCount(bits);
				ResolveCell(self, index++);
			}

			// A Disabled toggle invalidates the remaining cells even if they were untouched.
			for (; index < maxIndex; index++)
				if (disabledChanged || (touched[index >> 6] & (1UL << (index & 63))) != 0)
					ResolveCell(self, index);

			Hash = Sync.HashPlayer(self.Owner) + self.World.WorldTick;
			disabledChanged = false;
		}

		void MarkTouched(int index) => touched[index >> 6] |= 1UL << (index & 63);

		void ResolveCell(Actor self, int index)
		{
			touched[index >> 6] &= ~(1UL << (index & 63));

			var type = ShroudCellType.Shroud;
			if (explored[index])
			{
				var count = visibleCount[index];
				if (!shroudGenerationEnabled || count > 0 || generatedShroudCount[index] == 0)
				{
					if (passiveVisibilityEnabled)
						count += passiveVisibleCount[index];

					type = count > 0 ? ShroudCellType.Visible : ShroudCellType.Fog;
				}
			}

			var oldResolvedType = resolvedType[index];
			if (type == oldResolvedType && !disabledChanged)
				return;

			resolvedType[index] = type;
			var puv = resolvedType.PPosFromIndex(index);
			if (map.ContainsShroudCell(puv))
				OnShroudChanged(puv);

			if (map.Contains(puv) && !disabledChanged && (fogEnabled || !ExploreMapEnabled))
			{
				if (type == ShroudCellType.Visible)
					RevealedCells++;
				else if (fogEnabled && oldResolvedType == ShroudCellType.Visible)
					RevealedCells--;
			}

			if (self.Owner.WinState == WinState.Lost)
				RevealedCells = 0;
		}

		public static void AddProjectedCellsInRange(HashSet<PPos> destination, Map map, WPos pos, WDist minRange, WDist maxRange, int maxHeightDelta = -1)
		{
			var r = (maxRange.Length + 1023 + 512) / 1024;
			var minLimit = minRange.LengthSquared;
			var maxLimit = maxRange.LengthSquared;

			var projectedPos = pos - new WVec(0, pos.Z, pos.Z);
			var projectedCell = map.CellContaining(projectedPos);
			var heightStep = map.Grid.Type == MapGridType.RectangularIsometric ? 724 : 512;
			var projectedHeight = pos.Z / heightStep;

			foreach (var c in map.FindTilesInAnnulus(projectedCell, minRange.Length / 1024, r, true))
			{
				var dist = (map.CenterOfCell(c) - projectedPos).HorizontalLengthSquared;
				if (dist <= maxLimit && (dist == 0 || dist > minLimit))
				{
					var puv = (PPos)c.ToMPos(map);
					if (maxHeightDelta < 0 || map.ProjectedHeight(puv) < projectedHeight + maxHeightDelta)
						destination.Add(puv);
				}
			}
		}

		public static IEnumerable<PPos> ProjectedCellsInRange(Map map, WPos pos, WDist minRange, WDist maxRange, int maxHeightDelta = -1)
		{
			// Account for potential extra half-cell from odd-height terrain
			var r = (maxRange.Length + 1023 + 512) / 1024;
			var minLimit = minRange.LengthSquared;
			var maxLimit = maxRange.LengthSquared;

			// Project actor position into the shroud plane
			var projectedPos = pos - new WVec(0, pos.Z, pos.Z);
			var projectedCell = map.CellContaining(projectedPos);
			var heightStep = map.Grid.Type == MapGridType.RectangularIsometric ? 724 : 512;
			var projectedHeight = pos.Z / heightStep;

			foreach (var c in map.FindTilesInAnnulus(projectedCell, minRange.Length / 1024, r, true))
			{
				var dist = (map.CenterOfCell(c) - projectedPos).HorizontalLengthSquared;
				if (dist <= maxLimit && (dist == 0 || dist > minLimit))
				{
					var puv = (PPos)c.ToMPos(map);
					if (maxHeightDelta < 0 || map.ProjectedHeight(puv) < projectedHeight + maxHeightDelta)
						yield return puv;
				}
			}
		}

		public static IEnumerable<PPos> ProjectedCellsInRange(Map map, CPos cell, WDist range, int maxHeightDelta = -1)
		{
			return ProjectedCellsInRange(map, map.CenterOfCell(cell), WDist.Zero, range, maxHeightDelta);
		}

		/// <summary>
		/// Exact Red Alert 2 1.006 Sight_From / Create_Gap cell circle:
		/// projects pos onto the shroud plane and tests integer cell offsets dx^2 + dy^2 &lt; (radiusCells + 1)^2,
		/// optionally enforcing RevealByHeight (cellLevel &lt; unitLevel + maxHeightDelta, i.e. cellLevel &lt;= unitLevel + 3 for maxHeightDelta = 4).
		/// </summary>
		public static PPos[] Ra2ProjectedCellsInRange(Map map, WPos pos, int radiusCells, int maxHeightDelta = -1)
		{
			if (radiusCells <= 0)
				return Array.Empty<PPos>();

			var projectedPos = pos - new WVec(0, pos.Z, pos.Z);
			var projectedCell = map.CellContaining(projectedPos);
			var heightStep = map.Grid.Type == MapGridType.RectangularIsometric ? 724 : 512;
			var unitLevel = pos.Z / heightStep;
			var maxDistSq = (radiusCells + 1) * (radiusCells + 1);

			var result = scratchRa2Cells ??= new List<PPos>((2 * radiusCells + 1) * (2 * radiusCells + 1));
			result.Clear();
			for (var dx = -radiusCells; dx <= radiusCells; dx++)
			{
				var dxSq = dx * dx;
				for (var dy = -radiusCells; dy <= radiusCells; dy++)
				{
					if (dxSq + dy * dy >= maxDistSq)
						continue;

					var c = new CPos(projectedCell.X + dx, projectedCell.Y + dy);
					var puv = (PPos)c.ToMPos(map);
					if (!map.ContainsShroudCell(puv))
						continue;

					if (maxHeightDelta >= 0 && map.ProjectedHeight(puv) >= unitLevel + maxHeightDelta)
						continue;

					result.Add(puv);
				}
			}

			return result.ToArray();
		}

		public static int FillRa2ProjectedCellsInRange(Map map, WPos pos, int radiusCells, int maxHeightDelta, ref PPos[] buffer)
		{
			if (radiusCells <= 0)
				return 0;

			var projectedPos = pos - new WVec(0, pos.Z, pos.Z);
			var projectedCell = map.CellContaining(projectedPos);
			var heightStep = map.Grid.Type == MapGridType.RectangularIsometric ? 724 : 512;
			var unitLevel = pos.Z / heightStep;
			var maxDistSq = (radiusCells + 1) * (radiusCells + 1);

			var maxCells = (2 * radiusCells + 1) * (2 * radiusCells + 1);
			if (buffer == null || buffer.Length < maxCells)
				buffer = new PPos[maxCells];

			var count = 0;
			for (var dx = -radiusCells; dx <= radiusCells; dx++)
			{
				var dxSq = dx * dx;
				for (var dy = -radiusCells; dy <= radiusCells; dy++)
				{
					if (dxSq + dy * dy >= maxDistSq)
						continue;

					var c = new CPos(projectedCell.X + dx, projectedCell.Y + dy);
					var puv = (PPos)c.ToMPos(map);
					if (!map.ContainsShroudCell(puv))
						continue;

					if (maxHeightDelta >= 0 && map.ProjectedHeight(puv) >= unitLevel + maxHeightDelta)
						continue;

					buffer[count++] = puv;
				}
			}

			return count;
		}

		public static int FillRa2ProjectedCellIndices(Map map, WPos pos, int radiusCells, int maxHeightDelta, ref int[] buffer)
		{
			if (radiusCells <= 0)
				return 0;

			var projectedPos = pos - new WVec(0, pos.Z, pos.Z);
			var projectedCell = map.CellContaining(projectedPos);
			var heightStep = map.Grid.Type == MapGridType.RectangularIsometric ? 724 : 512;
			var unitLevel = pos.Z / heightStep;
			var maxDistSq = (radiusCells + 1) * (radiusCells + 1);
			var gridType = map.Grid.Type;
			var mapWidth = map.MapSize.X;
			var checkHeight = maxHeightDelta >= 0 && map.MaxProjectedHeight >= unitLevel + maxHeightDelta;
			var heightLimit = unitLevel + maxHeightDelta;

			var maxCells = (2 * radiusCells + 1) * (2 * radiusCells + 1);
			if (buffer == null || buffer.Length < maxCells)
				buffer = new int[maxCells];

			var count = 0;
			for (var dx = -radiusCells; dx <= radiusCells; dx++)
			{
				var dxSq = dx * dx;
				var cx = projectedCell.X + dx;
				for (var dy = -radiusCells; dy <= radiusCells; dy++)
				{
					if (dxSq + dy * dy >= maxDistSq)
						continue;

					var puv = (PPos)new CPos(cx, projectedCell.Y + dy).ToMPos(gridType);
					if (!map.ContainsShroudCell(puv))
						continue;

					if (checkHeight && map.ProjectedHeight(puv) >= heightLimit)
						continue;

					buffer[count++] = puv.V * mapWidth + puv.U;
				}
			}

			return count;
		}

		public void AddPrevalidatedSource(object key, SourceType type, int[] indices, int count)
		{
			if (sources.ContainsKey(key))
				throw new InvalidOperationException("Attempting to add duplicate shroud source");

			if (count > 0)
			{
				anyCellTouched = true;
				switch (type)
				{
					case SourceType.PassiveVisibility:
						passiveVisibilityEnabled = true;
						if (!info.Ra2ShroudBehavior)
						{
							for (var i = 0; i < count; i++)
							{
								var index = indices[i];
								MarkTouched(index);
								passiveVisibleCount[index]++;
								explored[index] = true;
							}
						}
						else
						{
							for (var i = 0; i < count; i++)
							{
								var index = indices[i];
								MarkTouched(index);
								passiveVisibleCount[index]++;
								if (generatedShroudCount[index] == 0)
									explored[index] = true;
							}
						}

						break;
					case SourceType.Visibility:
						for (var i = 0; i < count; i++)
						{
							var index = indices[i];
							MarkTouched(index);
							visibleCount[index]++;
							explored[index] = true;
						}

						break;
					case SourceType.Shroud:
						shroudGenerationEnabled = true;
						if (info.Ra2ShroudBehavior)
						{
							for (var i = 0; i < count; i++)
							{
								var index = indices[i];
								MarkTouched(index);
								generatedShroudCount[index]++;
								if (visibleCount[index] == 0)
									explored[index] = false;
							}
						}
						else
						{
							for (var i = 0; i < count; i++)
							{
								var index = indices[i];
								MarkTouched(index);
								generatedShroudCount[index]++;
							}
						}

						break;
				}
			}

			sources[key] = new ShroudSource(type, indices, count);
		}

		public void AddSource(object key, SourceType type, PPos[] projectedCells)
		{
			AddSource(key, type, projectedCells, projectedCells.Length);
		}

		public void AddSource(object key, SourceType type, PPos[] projectedCells, int count)
		{
			if (sources.ContainsKey(key))
				throw new InvalidOperationException("Attempting to add duplicate shroud source");

			var hasShroudCell = false;
			for (var i = 0; i < count; i++)
			{
				var puv = projectedCells[i];

				// Native isometric maps retain visibility on the stored terrain around the usable area.
				if (!map.ContainsShroudCell(puv))
					continue;

				hasShroudCell = true;
				var index = explored.Index(puv);
				MarkTouched(index);
				anyCellTouched = true;
				switch (type)
				{
					case SourceType.PassiveVisibility:
						passiveVisibilityEnabled = true;
						passiveVisibleCount[index]++;
						if (!info.Ra2ShroudBehavior || generatedShroudCount[index] == 0)
							explored[index] = true;
						break;
					case SourceType.Visibility:
						visibleCount[index]++;
						explored[index] = true;
						break;
					case SourceType.Shroud:
						shroudGenerationEnabled = true;
						generatedShroudCount[index]++;
						if (info.Ra2ShroudBehavior && visibleCount[index] == 0)
							explored[index] = false;
						break;
				}
			}

			sources[key] = new ShroudSource(type, projectedCells, count, hasShroudCell);
		}

		public void TouchSource(object key)
		{
			if (sources.TryGetValue(key, out var state) && state.HasShroudCell)
				anySourceTouched = true;
		}

		public void RemoveSource(object key)
		{
			if (!sources.TryGetValue(key, out var state))
				return;

			if (state.PrevalidatedIndices != null)
			{
				var indices = state.PrevalidatedIndices;
				var count = state.Count;
				if (count > 0)
				{
					anyCellTouched = true;
					switch (state.Type)
					{
						case SourceType.PassiveVisibility:
							for (var i = 0; i < count; i++)
							{
								var index = indices[i];
								MarkTouched(index);
								passiveVisibleCount[index]--;
							}

							break;
						case SourceType.Visibility:
							if (info.Ra2ShroudBehavior)
							{
								for (var i = 0; i < count; i++)
								{
									var index = indices[i];
									MarkTouched(index);
									if (--visibleCount[index] == 0 && generatedShroudCount[index] > 0)
										explored[index] = false;
								}
							}
							else
							{
								for (var i = 0; i < count; i++)
								{
									var index = indices[i];
									MarkTouched(index);
									visibleCount[index]--;
								}
							}

							break;
						case SourceType.Shroud:
							if (info.Ra2ShroudBehavior)
							{
								for (var i = 0; i < count; i++)
								{
									var index = indices[i];
									MarkTouched(index);
									if (--generatedShroudCount[index] == 0 && passiveVisibleCount[index] > 0)
										explored[index] = true;
								}
							}
							else
							{
								for (var i = 0; i < count; i++)
								{
									var index = indices[i];
									MarkTouched(index);
									generatedShroudCount[index]--;
								}
							}

							break;
					}
				}

				sources.Remove(key);
				return;
			}

			var cells = state.ProjectedCells;
			var cellCount = state.Count;
			for (var i = 0; i < cellCount; i++)
			{
				var puv = cells[i];

				// Match the domain used by AddSource.
				if (map.ContainsShroudCell(puv))
				{
					var index = explored.Index(puv);
					MarkTouched(index);
					anyCellTouched = true;
					switch (state.Type)
					{
						case SourceType.PassiveVisibility:
							passiveVisibleCount[index]--;
							break;
						case SourceType.Visibility:
							visibleCount[index]--;
							if (info.Ra2ShroudBehavior && visibleCount[index] == 0 && generatedShroudCount[index] > 0)
								explored[index] = false;
							break;
						case SourceType.Shroud:
							generatedShroudCount[index]--;
							if (info.Ra2ShroudBehavior && generatedShroudCount[index] == 0 && passiveVisibleCount[index] > 0)
								explored[index] = true;
							break;
					}
				}
			}

			sources.Remove(key);
		}

		public void ExploreProjectedCells(IEnumerable<PPos> cells)
		{
			foreach (var puv in cells)
			{
				if (map.ContainsShroudCell(puv))
				{
					var index = explored.Index(puv);
					if (!explored[index])
					{
						MarkTouched(index);
						anyCellTouched = true;
						explored[index] = true;
					}
				}
			}
		}

		public void UnexploreProjectedCells(IEnumerable<PPos> cells)
		{
			foreach (var puv in cells)
			{
				if (map.ContainsShroudCell(puv))
				{
					var index = explored.Index(puv);
					if (explored[index] && visibleCount[index] + passiveVisibleCount[index] <= 0)
					{
						MarkTouched(index);
						anyCellTouched = true;
						explored[index] = false;
					}
				}
			}
		}

		public void Explore(Shroud s)
		{
			if (map.Bounds != s.map.Bounds)
				throw new ArgumentException("The map bounds of these shrouds do not match.", nameof(s));

			foreach (var puv in map.ShroudCells)
			{
				var index = explored.Index(puv);
				if (!explored[index] && s.explored[index])
				{
					MarkTouched(index);
					anyCellTouched = true;
					explored[index] = true;
				}
			}
		}

		public void ExploreAll()
		{
			foreach (var puv in map.ShroudCells)
			{
				var index = explored.Index(puv);
				if (!explored[index])
				{
					MarkTouched(index);
					anyCellTouched = true;
					explored[index] = true;
				}
			}
		}

		public void ResetExploration()
		{
			foreach (var puv in map.ShroudCells)
			{
				var index = explored.Index(puv);
				MarkTouched(index);
				explored[index] = info.Ra2ShroudBehavior
					? visibleCount[index] > 0 || (passiveVisibleCount[index] > 0 && generatedShroudCount[index] == 0)
					: visibleCount[index] + passiveVisibleCount[index] > 0;
			}

			anyCellTouched = true;
		}

		public virtual bool IsExplored(WPos pos)
		{
			return IsExplored(map.ProjectedCellCovering(pos));
		}

		public virtual bool IsExplored(CPos cell)
		{
			return IsExplored(cell.ToMPos(map));
		}

		public bool IsExplored(MPos uv)
		{
			if (!map.Contains(uv))
				return false;

			foreach (var puv in map.ProjectedCellsCovering(uv))
				if (IsExplored(puv))
					return true;

			return false;
		}

		public bool IsExplored(PPos puv)
		{
			if (Disabled)
				return map.ContainsShroudCell(puv);

			return resolvedType.Contains(puv) && resolvedType[puv] > ShroudCellType.Shroud;
		}

		public virtual bool IsVisible(WPos pos)
		{
			return IsVisible(map.ProjectedCellCovering(pos));
		}

		public virtual bool IsVisible(CPos cell)
		{
			return IsVisible(cell.ToMPos(map));
		}

		public bool IsVisible(MPos uv)
		{
			foreach (var puv in map.ProjectedCellsCovering(uv))
				if (IsVisible(puv))
					return true;

			return false;
		}

		// In internal shroud coords
		public bool IsVisible(PPos puv)
		{
			if (!FogEnabled)
				return IsExplored(puv);

			return resolvedType.Contains(puv) && resolvedType[puv] == ShroudCellType.Visible;
		}

		public bool Contains(PPos uv)
		{
			// Check that uv is inside the map area. There is nothing special
			// about explored here: any of the CellLayers would have been suitable.
			return explored.Contains(uv);
		}

		public CellVisibility GetVisibility(WPos pos)
		{
			return GetVisibility(map.ProjectedCellCovering(pos));
		}

		// PERF: Combine IsExplored and IsVisible.
		public CellVisibility GetVisibility(PPos puv)
		{
			var state = CellVisibility.Hidden;

			if (Disabled)
			{
				if (fogEnabled)
				{
					// Shroud disabled, Fog enabled
					if (resolvedType.Contains(puv))
					{
						state |= CellVisibility.Explored;

						if (resolvedType[puv] == ShroudCellType.Visible)
							state |= CellVisibility.Visible;
					}
				}
				else if (map.ContainsShroudCell(puv))
					state |= CellVisibility.Explored | CellVisibility.Visible;
			}
			else
			{
				if (fogEnabled)
				{
					// Shroud and Fog enabled
					if (resolvedType.Contains(puv))
					{
						var rt = resolvedType[puv];
						if (rt == ShroudCellType.Visible)
							state |= CellVisibility.Explored | CellVisibility.Visible;
						else if (rt > ShroudCellType.Shroud)
							state |= CellVisibility.Explored;
					}
				}
				else if (resolvedType.Contains(puv))
				{
					// We do not set Explored since IsExplored may return false.
					state |= CellVisibility.Visible;

					if (resolvedType[puv] > ShroudCellType.Shroud)
						state |= CellVisibility.Explored;
				}
			}

			return state;
		}
	}
}
