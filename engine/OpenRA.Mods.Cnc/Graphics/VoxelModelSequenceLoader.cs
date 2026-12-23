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
using System.IO;
using OpenRA.FileSystem;
using OpenRA.Graphics;

namespace OpenRA.Mods.Cnc.Graphics
{
	public class VoxelModelSequenceLoader : IModelSequenceLoader
	{
		public Action<string> OnMissingModelError { get; set; }

		public VoxelModelSequenceLoader(ModData modData) { }

		public IModelCache CacheModels(IReadOnlyFileSystem fileSystem, ModData modData, IReadOnlyDictionary<string, MiniYamlNode> modelSequences)
		{
			var cache = new VoxelModelCache(fileSystem, modData);
			var allowMissingOrMalformed = !string.IsNullOrEmpty(modData?.Manifest?.ExternalModId);
			if (allowMissingOrMalformed)
			{
				// PERF: External mods (e.g. Mental Omega with 400+ VXLs) render units via WithRa2VoxelUnit on demand.
				// Register definitions lazily so map/shellmap loading doesn't waste 20+ seconds building unused GL voxel sheets.
				foreach (var kv in modelSequences)
					cache.RegisterLazyModel(kv.Key, kv.Value.Value);

				return cache;
			}

			var lastDisplayTick = Environment.TickCount64;
			foreach (var kv in modelSequences)
			{
				var now = Environment.TickCount64;
				if (now - lastDisplayTick >= 150)
				{
					lastDisplayTick = now;
					modData.LoadScreen?.Display();
				}

				try
				{
					cache.CacheModel(kv.Key, kv.Value.Value, false);
				}
				catch (FileNotFoundException ex)
				{
					Console.WriteLine(ex);

					// Eat the FileNotFound exceptions from missing sprites
					OnMissingModelError?.Invoke(ex.Message);
				}
			}

			cache.LoadComplete();

			return cache;
		}
	}

	public sealed class VoxelModelCache : IModelCache
	{
		readonly VoxelLoader loader;
		readonly Dictionary<string, Dictionary<string, IModel>> models = new();
		readonly Dictionary<string, MiniYaml> lazyDefinitions = new();

		public VoxelModelCache(IReadOnlyFileSystem fileSystem, ModData modData = null)
		{
			loader = new VoxelLoader(fileSystem, modData);
		}

		public void RegisterLazyModel(string model, MiniYaml definition)
		{
			lazyDefinitions[model] = definition;
		}

		void EnsureLazyLoaded(string model)
		{
			if (models.ContainsKey(model) || !lazyDefinitions.TryGetValue(model, out var def))
				return;

			lazyDefinitions.Remove(model);
			CacheModel(model, def, allowMissingOrMalformed: true);
			loader.RefreshBuffer();
		}

		public void CacheModel(string model, MiniYaml definition, bool allowMissingOrMalformed = false)
		{
			if (!allowMissingOrMalformed)
			{
				models.Add(model, definition.ToDictionary(my => LoadVoxel(model, my)));
				return;
			}

			var seqs = new Dictionary<string, IModel>();
			foreach (var node in definition.Nodes)
			{
				try
				{
					seqs[node.Key] = LoadVoxel(model, node.Value);
				}
				catch (Exception ex)
				{
					Log.Write("debug", $"Skipping missing/malformed external mod voxel `{model}.{node.Key}`: {ex.Message}");
				}
			}

			if (seqs.Count > 0)
				models[model] = seqs;
		}

		public void LoadComplete()
		{
			loader.RefreshBuffer();
			loader.Finish();
		}

		IModel LoadVoxel(string unit, MiniYaml info)
		{
			var vxl = unit;
			var hva = unit;
			if (info.Value != null)
			{
				var fields = info.Value.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
				if (fields.Length >= 1)
					vxl = hva = fields[0].Trim();

				if (fields.Length >= 2)
					hva = fields[1].Trim();
			}

			return loader.Load(vxl, hva);
		}

		public IModel GetModel(string model)
		{
			return loader.Load(model, model);
		}

		public IModel GetModelSequence(string model, string sequence)
		{
			EnsureLazyLoaded(model);
			try { return models[model][sequence]; }
			catch (KeyNotFoundException)
			{
				if (models.ContainsKey(model))
					throw new InvalidOperationException(
						$"Model `{model}` does not have a sequence `{sequence}`");
				else
					throw new InvalidOperationException(
						$"Model `{model}` does not have any sequences defined.");
			}
		}

		public bool HasModelSequence(string model, string sequence)
		{
			EnsureLazyLoaded(model);
			if (!models.ContainsKey(model))
				throw new InvalidOperationException(
					$"Model `{model}` does not have any sequences defined.");

			return models[model].ContainsKey(sequence);
		}

		public IVertexBuffer<Vertex> VertexBuffer => loader.VertexBuffer;

		public void Dispose()
		{
			loader.Dispose();
		}
	}
}
