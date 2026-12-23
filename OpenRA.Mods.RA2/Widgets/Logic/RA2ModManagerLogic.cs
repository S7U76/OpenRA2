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
using System.Diagnostics;
using System.IO;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Mods;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public class RA2ModManagerLogic : ChromeLogic
	{
		readonly ModData modData;
		readonly ScrollPanelWidget modList;
		readonly ScrollItemWidget template;
		readonly LabelWidget activeStatus;
		readonly LabelWidget modTitle;
		readonly LabelWidget modMeta;
		readonly LabelWidget modTags;
		readonly LabelWidget modDesc;
		readonly LabelWidget modPath;
		readonly ButtonWidget activateButton;

		readonly List<RA2ExternalModInfo> mods = new();
		string selectedModId = "";

		[ObjectCreator.UseCtor]
		public RA2ModManagerLogic(Widget widget, ModData modData, Action onExit)
		{
			this.modData = modData;

			modList = widget.Get<ScrollPanelWidget>("MOD_LIST");
			template = modList.Get<ScrollItemWidget>("MOD_TEMPLATE");
			activeStatus = widget.Get<LabelWidget>("ACTIVE_STATUS");
			modTitle = widget.Get<LabelWidget>("MOD_TITLE");
			modMeta = widget.Get<LabelWidget>("MOD_META");
			modTags = widget.Get<LabelWidget>("MOD_TAGS");
			modDesc = widget.Get<LabelWidget>("MOD_DESC");
			modPath = widget.Get<LabelWidget>("MOD_PATH");
			activateButton = widget.Get<ButtonWidget>("ACTIVATE_BUTTON");

			selectedModId = RA2ExternalModManager.ActiveMod?.Id ?? "";

			activeStatus.GetText = () =>
			{
				var integrityHash = modData.Integrity.Value.ContentHash;
				var shortSync = !string.IsNullOrEmpty(integrityHash) && integrityHash.Length >= 8 ? integrityHash[..8] : "";
				return RA2ExternalModManager.ActiveMod == null
					? $"Active: Vanilla Base Game  |  Sync: {shortSync}"
					: $"Active: {RA2ExternalModManager.GetActiveModSummary()}  |  Sync: {shortSync}";
			};

			widget.Get<ButtonWidget>("OPEN_FOLDER_BUTTON").OnClick = OpenModsFolder;
			widget.Get<ButtonWidget>("REFRESH_BUTTON").OnClick = RebuildModList;

			activateButton.IsDisabled = () =>
			{
				if (string.Equals(selectedModId, RA2ExternalModManager.ActiveMod?.Id ?? "", StringComparison.OrdinalIgnoreCase))
					return true;

				var selected = mods.Find(m => string.Equals(m.Id, selectedModId, StringComparison.OrdinalIgnoreCase));
				return selected != null && !selected.SupportsBaseMod(modData.Manifest.Id);
			};
			activateButton.OnClick = () =>
			{
				Game.Settings.Game.ExternalMod = selectedModId ?? "";
				Game.Settings.Save();
				RA2ExternalModManager.Reset();
				Ui.CloseWindow();
				var targetModId = modData.Manifest.Id;
				Game.RunAfterTick(() => Game.InitializeMod(targetModId, Arguments.Empty));
			};

			widget.Get<ButtonWidget>("BACK_BUTTON").OnClick = () =>
			{
				Ui.CloseWindow();
				onExit?.Invoke();
			};

			RebuildModList();
		}

		void RebuildModList()
		{
			modList.RemoveChildren();
			mods.Clear();

			// Entry 0: Vanilla Base Game
			AddListItem("", "None (Vanilla Base Game)");

			foreach (var mod in RA2ExternalModManager.DiscoverMods())
			{
				mods.Add(mod);
				var label = mod.SupportsBaseMod(modData.Manifest.Id)
					? mod.Title
					: $"{mod.Title} [{mod.BaseMod.ToUpperInvariant()} ONLY]";
				AddListItem(mod.Id, label);
			}

			UpdateDetails();
		}

		void AddListItem(string modId, string label)
		{
			var item = ScrollItemWidget.Setup(
				template,
				() => string.Equals(selectedModId, modId, StringComparison.OrdinalIgnoreCase),
				() =>
				{
					selectedModId = modId;
					UpdateDetails();
				});

			item.Get<LabelWidget>("LABEL").GetText = () => label;
			modList.AddChild(item);
		}

		void UpdateDetails()
		{
			var mod = mods.Find(m => string.Equals(m.Id, selectedModId, StringComparison.OrdinalIgnoreCase));
			if (mod == null)
			{
				modTitle.Text = "Vanilla Base Game";
				modMeta.Text = $"Base: {modData.Manifest.Id.ToUpperInvariant()}  |  Mode: Built-in YAML";
				modTags.Text = "No external mod overrides active.";
				modDesc.Text = "Drop any HD mod, Classic RA2/YR mod, or Mental Omega folder into Content/mods/<ModName>/ and click Refresh.";
				modPath.Text = $"Mods folder: {RA2ExternalModManager.GetPrimaryModsDirectory()}";
				return;
			}

			modTitle.Text = mod.Title;
			var ver = string.IsNullOrWhiteSpace(mod.Version) ? "" : $"  |  v{mod.Version}";
			var author = string.IsNullOrWhiteSpace(mod.Author) ? "" : $"  |  by {mod.Author}";
			var compatible = mod.SupportsBaseMod(modData.Manifest.Id);
			var baseLabel = mod.BaseMod.Equals("yr", StringComparison.OrdinalIgnoreCase)
				? "YR ONLY"
				: mod.BaseMod.ToUpperInvariant();
			modMeta.Text = $"Base: {baseLabel}  |  Mode: {mod.Mode}{ver}{author}";

			var tags = new List<string>();
			if (mod.HasHdAssets) tags.Add("HD/Assets");
			if (mod.HasMixArchives) tags.Add($"MIX ({mod.MixFiles.Count})");
			if (mod.HasIniRules) tags.Add($"INI ({mod.RulesIniFiles.Count + mod.ArtIniFiles.Count + mod.SoundIniFiles.Count})");
			if (mod.HasCsfStrings) tags.Add($"CSF ({mod.CsfFiles.Count})");
			modTags.Text = tags.Count > 0 ? "Detected: " + string.Join(" + ", tags) : "Metadata-only mod";

			if (!compatible)
			{
				var reqName = mod.BaseMod.Equals("yr", StringComparison.OrdinalIgnoreCase) ? "Yuri's Revenge (YR)" : mod.BaseMod.ToUpperInvariant();
				modDesc.Text = $"Incompatible with {modData.Manifest.Id.ToUpperInvariant()}. This mod requires {reqName} — launch {reqName} to activate it.";
			}
			else
			{
				modDesc.Text = string.IsNullOrWhiteSpace(mod.Description)
					? $"External mod folder '{mod.Id}'. Activate & Reload to mount its archives, CSF strings, and HD assets."
					: mod.Description;
			}

			modPath.Text = $"Path: {mod.DirectoryPath}";
		}

		static void OpenModsFolder()
		{
			try
			{
				var dir = RA2ExternalModManager.GetPrimaryModsDirectory();
				Directory.CreateDirectory(dir);
				Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
			}
			catch (Exception ex)
			{
				Log.Write("debug", $"[ExternalMod] Could not open mods folder: {ex.Message}");
			}
		}
	}
}
