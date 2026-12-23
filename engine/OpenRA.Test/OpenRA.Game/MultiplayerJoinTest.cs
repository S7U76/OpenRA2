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

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.Common.Widgets.Logic;
using OpenRA.Network;
using OpenRA.Widgets;

namespace OpenRA.Test
{
	[TestFixture]
	public class MultiplayerJoinTest
	{
		[TestCase(TestName = "Server running the active mod and version is compatible without external mod metadata")]
		public void ActiveModIsCompatibleWithoutExternalRegistration()
		{
			var emptyExternalMods = new Dictionary<string, ExternalMod>();

			Assert.That(GameServer.IsCompatibleMod("ra2", "{DEV_VERSION}", "ra2", "{DEV_VERSION}", emptyExternalMods), Is.True);
			Assert.That(GameServer.IsCompatibleMod("ra2", "other-version", "ra2", "{DEV_VERSION}", emptyExternalMods), Is.False);
			Assert.That(GameServer.IsCompatibleMod("ra", "{DEV_VERSION}", "ra2", "{DEV_VERSION}", emptyExternalMods), Is.False);
		}

		[TestCase(TestName = "Reparented join button is not repositioned by ServerListLogic")]
		public void ReparentedJoinButtonIsNotRepositioned()
		{
			var originalParent = new ContainerWidget();
			var newParent = new ContainerWidget();
			var joinButton = new ContainerWidget();

			originalParent.AddChild(joinButton);
			Assert.That(ServerListLogic.ShouldRepositionJoinButton(joinButton, originalParent), Is.True);

			originalParent.RemoveChild(joinButton);
			newParent.AddChild(joinButton);
			Assert.That(ServerListLogic.ShouldRepositionJoinButton(joinButton, originalParent), Is.False);
		}
	}
}
