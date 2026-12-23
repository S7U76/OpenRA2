#region Copyright & License Information
/*
 * Copyright (c) 2026 Sami Saad (S7U76) - OpenRA2 Launcher
 * Source code is licensed under the GNU General Public License v3.0 (see LICENSE).
 * Launcher icon/branding assets (Assets/openra2-icon.*) are All Rights Reserved (see BRANDING.md).
 */
#endregion

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace OpenRA.RA2Launcher;

public sealed class App : Application
{
	public override void Initialize()
	{
		AvaloniaXamlLoader.Load(this);
	}

	public override void OnFrameworkInitializationCompleted()
	{
		if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
			desktop.MainWindow = new MainWindow(Program.RootDir);

		base.OnFrameworkInitializationCompleted();
	}
}
