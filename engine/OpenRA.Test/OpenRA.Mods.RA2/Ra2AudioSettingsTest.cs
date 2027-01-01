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

using System.IO;
using NUnit.Framework;

namespace OpenRA.Test
{
	[TestFixture]
	public class Ra2AudioSettingsTest
	{
		[Test]
		public void SoundMuteAlwaysDefaultsToFalseOnLoadAndDoesNotPersist()
		{
			var tempDir = Path.Combine(Path.GetTempPath(), "openra2-audio-settings-" + Path.GetRandomFileName());
			Directory.CreateDirectory(tempDir);
			try
			{
				var settingsPath = Path.Combine(tempDir, "settings.yaml");
				File.WriteAllText(settingsPath, "Sound:\n\tSoundVolume: 0.8\n\tMute: True\n");

				var loaded = new Settings(settingsPath, Arguments.Empty);
				Assert.That(loaded.Sound.Mute, Is.False, "Game must never start muted from persisted settings.yaml.");
				Assert.That(loaded.Sound.SoundVolume, Is.EqualTo(0.8f).Within(0.001f));

				loaded.Sound.Mute = true;
				loaded.Save();

				var savedText = File.ReadAllText(settingsPath);
				Assert.That(savedText, Does.Not.Contain("Mute:"), "Session mute state must not persist to settings.yaml.");

				var explicitCliMute = new Settings(settingsPath, new Arguments(new[] { "Sound.Mute=True" }));
				Assert.That(explicitCliMute.Sound.Mute, Is.True, "Explicit Sound.Mute=True CLI override must still work.");
			}
			finally
			{
				if (Directory.Exists(tempDir))
					Directory.Delete(tempDir, true);
			}
		}

		[Test]
		public void Ra2ToggleMuteHotkeyRequiresCtrlModifier()
		{
			var repoRoot = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", ".."));
			var hotkeysPath = Path.Combine(repoRoot, "mods", "ra2", "hotkeys.yaml");
			var yaml = File.ReadAllText(hotkeysPath);

			Assert.That(yaml, Does.Contain("ToggleMute: M Ctrl"));
		}
	}
}
