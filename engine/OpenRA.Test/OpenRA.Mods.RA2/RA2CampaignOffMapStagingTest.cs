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
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Campaign;

namespace OpenRA.Test
{
	[TestFixture]
	public class RA2CampaignOffMapStagingTest
	{
		sealed class StubInputBlocker : IWorldInputBlocker
		{
			public bool IsWorldInputBlocked { get; set; }
		}

		static void SetField(object target, string name, object value)
		{
			var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			Assert.That(field, Is.Not.Null, $"Field {name} not found on {target.GetType().Name}.");
			field.SetValue(target, value);
		}

		[Test]
		public void WorldInteractionControllerBlocksMouseInputAndCursorWhenInputLocked()
		{
			var blocker = new StubInputBlocker { IsWorldInputBlocked = true };
			var controller = (WorldInteractionControllerWidget)RuntimeHelpers.GetUninitializedObject(typeof(WorldInteractionControllerWidget));
			SetField(controller, "inputBlockers", new IWorldInputBlocker[] { blocker });

			var handled = controller.HandleMouseInput(new MouseInput(MouseInputEvent.Down, MouseButton.Left, new int2(50, 50), int2.Zero, Modifiers.None, 1));
			var cursor = controller.GetCursor(new int2(50, 50));

			Assert.That(handled, Is.True);
			Assert.That(cursor, Is.Null);
		}

		[Test]
		public void CampaignEngineImplementsWorldInputBlockerReflectingInputLockedState()
		{
			var engine = new RA2CampaignEngine(null, new RA2CampaignEngineInfo());
			IWorldInputBlocker blocker = engine;

			Assert.That(blocker.IsWorldInputBlocked, Is.False);

			var prop = typeof(RA2CampaignEngine).GetProperty("InputLocked", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			Assert.That(prop, Is.Not.Null);
			prop.SetValue(engine, true);
			Assert.That(blocker.IsWorldInputBlocked, Is.True);

			prop.SetValue(engine, false);
			Assert.That(blocker.IsWorldInputBlocked, Is.False);
		}

		[Test]
		public void BuildAction4RecruitKeysIdentifiesOffMapTanyaAndMcvCreateTeamActors()
		{
			const string CampaignIni = """
[Basic]
Player=Player House

[Houses]
0=Player House

[Player House]
Country=Player
PlayerControl=yes

[Triggers]
094DE03C=Player,<none>,Unlock Input 2,1,1,1,1,0
0822190C=Player,<none>,Soviet MCV,0,1,1,1,0

[Events]
094DE03C=1,13,0,36
0822190C=1,13,0,38

[Actions]
094DE03C=1,4,1,094F68EC,0,0,0,0,A
0822190C=1,4,1,0815EB2C,0,0,0,0,A

[TeamTypes]
0=094F68EC
1=0815EB2C

[094F68EC]
Name=Player - Tanya1
House=Player
TaskForce=079B84CC
Script=09680DBC

[0815EB2C]
Name=Soviet MCV
House=Player
TaskForce=0815EA1C
Script=0815B04C

[TaskForces]
0=079B84CC
1=0815EA1C

[079B84CC]
0=1,TANY

[0815EA1C]
0=1,SMCV

[ScriptTypes]
0=09680DBC
1=0815B04C

[09680DBC]
0=3,36

[0815B04C]
0=3,33
""";

			using var stream = new MemoryStream(Encoding.UTF8.GetBytes(CampaignIni));
			var data = RA2CampaignData.Load(stream, 50, 128);
			var engine = new RA2CampaignEngine(null, new RA2CampaignEngineInfo());
			var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));

			SetField(engine, "data", data);
			var byHouse = (Dictionary<string, Player>)typeof(RA2CampaignEngine)
				.GetField("playersByHouseName", BindingFlags.Instance | BindingFlags.NonPublic)
				.GetValue(engine);
			var byCountry = (Dictionary<string, Player>)typeof(RA2CampaignEngine)
				.GetField("playersByCountry", BindingFlags.Instance | BindingFlags.NonPublic)
				.GetValue(engine);
			byHouse["Player House"] = player;
			byCountry["Player"] = player;

			var method = typeof(RA2CampaignEngine).GetMethod("BuildAction4RecruitKeys", BindingFlags.Instance | BindingFlags.NonPublic);
			Assert.That(method, Is.Not.Null);
			var keys = (HashSet<(Player Owner, string ActorType)>)method.Invoke(engine, null);

			Assert.That(keys.Contains((player, "tany")), Is.True);
			Assert.That(keys.Contains((player, "smcv")), Is.True);
			Assert.That(keys.Contains((player, "e1")), Is.False);
		}

		[Test]
		public void CampaignTicksPerSecondScalesToRealTimeAt16MsAndOtherTimesteps()
		{
			Assert.That(RA2CampaignEngine.TicksPerSecondForTimestep(16), Is.EqualTo(63));
			Assert.That(RA2CampaignEngine.TicksPerSecondForTimestep(20), Is.EqualTo(50));
			Assert.That(RA2CampaignEngine.TicksPerSecondForTimestep(40), Is.EqualTo(25));
			Assert.That(RA2CampaignEngine.TicksPerSecondForTimestep(80), Is.EqualTo(15));
		}
	}
}
