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
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Network;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Test
{
	[TestFixture]
	[NonParallelizable]
	public class GroupDeployTest
	{
		[TestCase(false)]
		[TestCase(true)]
		public void CommandBarAndHotkeyUseTheSameGroupDirection(bool hotkey)
		{
			var world = Bare<World>();
			var orderManager = Bare<OrderManager>();
			var selection = new Selection();
			var orders = new List<Order>();
			var player = Bare<Player>();
			var traitDict = Field(world, "TraitDict").FieldType;
			Field(world, "TraitDict").SetValue(world, Activator.CreateInstance(traitDict));
			Field(world, "<LocalPlayer>k__BackingField").SetValue(world, player);
			Field(world, "OrderManager").SetValue(world, orderManager);
			Field(world, "Selection").SetValue(world, selection);
			Field(orderManager, "localOrders").SetValue(orderManager, orders);

			var old = AddUnit(world, player, 1, true);
			var fresh = AddUnit(world, player, 2, true);
			var other = AddUnit(world, player, 3, false);
			var selected = (HashSet<Actor>)Field(selection, "actors").GetValue(selection);
			selected.UnionWith(new[] { old.Actor, fresh.Actor, other.Actor });
			Field(selection, "<Hash>k__BackingField").SetValue(selection, 1);

			var panel = new ContainerWidget();
			var button = Bare<ButtonWidget>();
			button.Id = "DEPLOY";
			button.DisableKeySound = true;
			Field(button, "ModRules").SetValue(button, Bare<Ruleset>());
			button.Key = (HotkeyReference)Activator.CreateInstance(typeof(HotkeyReference), BindingFlags.Instance | BindingFlags.NonPublic,
				null, new object[] { (Func<Hotkey>)(() => new Hotkey(Keycode.D, Modifiers.None)) }, null);
			button.OnMouseDown = _ => { };
			button.OnMouseUp = _ => button.OnClick();
			Field(button, "Children").SetValue(button, new List<Widget>());
			var icon = Bare<ImageWidget>();
			icon.Id = "ICON";
			Field(icon, "Children").SetValue(icon, new List<Widget>());
			button.AddChild(icon);
			panel.AddChild(button);
			_ = new CommandBarLogic(panel, world, new Dictionary<string, MiniYaml>());

			var previousSettings = Game.Settings;
			var previousSound = Game.Sound;
			Game.Settings = Bare<Settings>();
			Field(Game.Settings, "Debug").SetValue(Game.Settings, new DebugSettings());
			Game.Sound = Bare<Sound>();
			Game.Sound.DisableAllSounds = true;
			try
			{
				void Press(params Actor[] expected)
				{
					orders.Clear();
					if (hotkey)
						Assert.That(button.HandleKeyPress(new KeyInput { Key = Keycode.D, Event = KeyInputEvent.Down }), Is.True);
					else
					{
						button.HandleMouseInput(new MouseInput(MouseInputEvent.Down, MouseButton.Left, int2.Zero, int2.Zero, Modifiers.None, 1));
						button.HandleMouseInput(new MouseInput(MouseInputEvent.Up, MouseButton.Left, int2.Zero, int2.Zero, Modifiers.None, 1));
					}

					Assert.That(orders.Select(o => o.Subject), Is.EqualTo(expected));
					foreach (var order in orders)
					{
						var wire = Order.Deserialize(null, new BinaryReader(new MemoryStream(order.Serialize())));
						Assert.That(wire.ExtraData, Is.EqualTo(order.ExtraData));
					}
				}

				Press(old.Actor, fresh.Actor, other.Actor);
				SetState(old.Trait, DeployState.Deployed);
				SetState(other.Trait, DeployState.Deployed);
				Press(fresh.Actor, other.Actor);
				Assert.That(orders[0].ExtraData, Is.EqualTo((uint)DeployState.Undeployed + 1));
				Assert.That(orders[1].ExtraData, Is.Zero);

				SetState(fresh.Trait, DeployState.Deployed);
				Press(old.Actor, fresh.Actor, other.Actor);
				Assert.That(orders[0].ExtraData, Is.EqualTo((uint)DeployState.Deployed + 1));

				foreach (var state in new[] { DeployState.Deploying, DeployState.Undeploying })
				{
					SetState(fresh.Trait, state);
					Press(other.Actor);
					SetState(old.Trait, DeployState.Undeployed);
					Press(old.Actor, other.Actor);
					SetState(old.Trait, DeployState.Deployed);
				}

				selected.Remove(fresh.Actor);
				selected.Remove(other.Actor);
				Field(selection, "<Hash>k__BackingField").SetValue(selection, 2);
				Press(old.Actor);
				var standOrder = orders.Single();
				SetState(old.Trait, DeployState.Undeployed);
				old.Trait.ResolveOrder(old.Actor, standOrder);
				Assert.That(old.Actor.CurrentActivity, Is.Null, "An order must be ignored if the actor changed state in transit.");

				Press(old.Actor);
				var deployOrder = orders.Single();
				old.Trait.ResolveOrder(old.Actor, deployOrder);
				Assert.That(old.Actor.CurrentActivity, Is.TypeOf<DeployForGrantedCondition>());
				SetState(old.Trait, DeployState.Deploying);
				Assert.That(old.Actor.CurrentActivity.TickOuter(old.Actor), Is.Null, "A delayed order must leave an active transition alone.");
			}
			finally
			{
				Game.Sound = previousSound;
				Game.Settings = previousSettings;
			}
		}

		static (Actor Actor, GrantConditionOnDeploy Trait) AddUnit(World world, Player owner, uint id, bool group)
		{
			var actor = Bare<Actor>();
			Field(actor, "World").SetValue(actor, world);
			Field(actor, "ActorID").SetValue(actor, id);
			Field(actor, "<Owner>k__BackingField").SetValue(actor, owner);
			Field(actor, "<IsInWorld>k__BackingField").SetValue(actor, true);
			var info = new GrantConditionOnDeployInfo();
			typeof(GrantConditionOnDeployInfo).GetField(nameof(GrantConditionOnDeployInfo.DeployAsGroup)).SetValue(info, group);
			Field(actor, "created").SetValue(actor, true);
			Field(actor, "Info").SetValue(actor, new ActorInfo("test", new TraitInfo[] { info }));
			var trait = new GrantConditionOnDeploy(new ActorInitializer(actor, new TypeDictionary()), info);
			actor.AddTrait(trait);
			return (actor, trait);
		}

		static void SetState(GrantConditionOnDeploy trait, DeployState state)
		{
			Field(trait, "<DeployState>k__BackingField").SetValue(trait, state);
		}

		static T Bare<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

		static FieldInfo Field(object instance, string name) => instance.GetType()
			.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
	}
}
