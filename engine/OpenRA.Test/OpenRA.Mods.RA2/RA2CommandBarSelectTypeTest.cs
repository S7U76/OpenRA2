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
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Widgets;
using OpenRA.Mods.RA2.Widgets.Logic;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Test
{
	[TestFixture]
	public class RA2CommandBarSelectTypeTest
	{
		sealed class FakeSelectable : ISelectable
		{
			public FakeSelectable(string cls) { Class = cls; }
			public string Class { get; }
		}

		static T Bare<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

		static FieldInfo Field(object instance, string name)
		{
			for (var t = instance.GetType(); t != null; t = t.BaseType)
			{
				var f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				if (f != null)
					return f;
			}

			throw new MissingFieldException(instance.GetType().FullName, name);
		}

		static Actor MakeActor(World world, Player owner, uint id, string selectionClass, bool disposed = false)
		{
			var actor = Bare<Actor>();
			Field(actor, "World").SetValue(actor, world);
			Field(actor, "ActorID").SetValue(actor, id);
			Field(actor, "<Owner>k__BackingField").SetValue(actor, owner);
			Field(actor, "Info").SetValue(actor, Bare<ActorInfo>());
			Field(actor, "<IsInWorld>k__BackingField").SetValue(actor, !disposed);
			Field(actor, "<Disposed>k__BackingField").SetValue(actor, disposed);

			var traitDict = Field(world, "TraitDict").GetValue(world);
			var addTrait = traitDict.GetType().GetMethod("AddTrait", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			addTrait.Invoke(traitDict, new object[] { actor, new FakeSelectable(selectionClass) });

			// ActorInfo.TraitInfos<T>() reads private traitInfos TypeDictionary
			var info = actor.Info;
			Field(info, "Name").SetValue(info, selectionClass);
			Field(info, "traits").SetValue(info, new TypeDictionary());

			return actor;
		}

		[Test]
		public void SelectionUtilsSkipsDisposedActors()
		{
			var world = Bare<World>();
			var traitDictType = Field(world, "TraitDict").FieldType;
			Field(world, "TraitDict").SetValue(world, Activator.CreateInstance(traitDictType));

			var player = Bare<Player>();
			var deadApoc = MakeActor(world, player, 3674, "apoc", disposed: true);
			var liveApoc = MakeActor(world, player, 3675, "apoc", disposed: false);

			var result = SelectionUtils.SelectActorsByOwnerAndSelectionClass(
				new[] { deadApoc, liveApoc },
				new[] { player },
				new[] { "apoc" }).ToArray();

			Assert.That(result, Is.EqualTo(new[] { liveApoc }));
		}

		[Test]
		public void SelectTypeDoesNotCrashWhenCachedSelectedActorIsDisposedBeforeSelectionTick()
		{
			var world = Bare<World>();
			var traitDictType = Field(world, "TraitDict").FieldType;
			Field(world, "TraitDict").SetValue(world, Activator.CreateInstance(traitDictType));

			var player = Bare<Player>();
			var selection = new Selection();
			Field(world, "<LocalPlayer>k__BackingField").SetValue(world, player);
			Field(world, "renderPlayer").SetValue(world, player);
			Field(world, "Selection").SetValue(world, selection);
			Field(world, "actors").SetValue(world, new Dictionary<uint, Actor>());
			Field(world, "actorList").SetValue(world, new List<Actor>());

			var apoc = MakeActor(world, player, 3674, "apoc", disposed: false);
			var selected = (HashSet<Actor>)Field(selection, "actors").GetValue(selection);
			selected.Add(apoc);
			Field(selection, "<Hash>k__BackingField").SetValue(selection, 1);

			var root = new ContainerWidget();
			var bar = new ContainerWidget();
			var selectTypeBtn = Bare<RA2CommandBarButtonWidget>();
			selectTypeBtn.Id = "SELECT_TYPE";
			Field(selectTypeBtn, "Children").SetValue(selectTypeBtn, new List<Widget>());
			var icon = Bare<ImageWidget>();
			icon.Id = "ICON";
			Field(icon, "Children").SetValue(icon, new List<Widget>());
			selectTypeBtn.AddChild(icon);
			bar.AddChild(selectTypeBtn);
			root.AddChild(bar);

			var modData = Bare<ModData>();
			_ = new RA2CommandBarLogic(bar, modData, world, Bare<WorldRenderer>());

			// Prime cached selectedActors while apoc is alive.
			Assert.That(selectTypeBtn.IsDisabled(), Is.False);

			// Simulate apoc dying and being disposed before Selection.ITick.Tick updates Selection.Hash.
			Field(apoc, "<IsInWorld>k__BackingField").SetValue(apoc, false);
			Field(apoc, "<Disposed>k__BackingField").SetValue(apoc, true);

			// Clicking Select Type must not throw InvalidOperationException from TraitDictionary.CheckDestroyed.
			Assert.DoesNotThrow(() => selectTypeBtn.OnClick());
			Assert.That(selectTypeBtn.IsDisabled(), Is.True);
		}
	}
}
