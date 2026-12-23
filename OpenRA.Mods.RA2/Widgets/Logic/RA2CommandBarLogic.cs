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
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Orders;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	/// <summary>
	/// Faithful port of Red Alert 2 AdvancedCommandBar / MultiplayerAdvancedCommandBar:
	/// Collapse/Expand thumb button
	/// - Team01 / Team02 left-click (Create -> Select -> Center, double-click within 25 ticks)
	/// and right-click (Clear team)
	/// TypeSelect (on-screen first, then all-map on second click)
	/// Deploy (immediate with RA2 group-deploy sync)
	/// Guard (immediate Area Guard at each unit's current cell, no targeting cursor)
	/// PlanningMode (toggle button + Z key, commits planned waypoints on toggle off)
	/// Beacon (toggles BeaconOrderGenerator)
	/// - Preserves non-bar keyboard hotkeys (Scatter, Stop, AttackMove).
	/// </summary>
	public class RA2CommandBarLogic : ChromeLogic
	{
		const int BarHeight = 32;
		const int TeamDoubleClickTicks = 25; // 25 frames in classic RA2

		readonly World world;
		readonly WorldRenderer worldRenderer;
		readonly ModData modData;
		readonly Widget root;

		int selectionHash;
		Actor[] selectedActors = Array.Empty<Actor>();
		TraitPair<IIssueDeployOrder>[] selectedDeploys = Array.Empty<TraitPair<IIssueDeployOrder>>();
		bool attackMoveDisabled = true;
		bool guardDisabled = true;
		bool scatterDisabled = true;
		bool stopDisabled = true;
		bool waypointModeDisabled = true;

		bool barOpen = true;
		int lastTeamClickGroup = -1;
		int lastTeamClickTick = -1000;
		bool typeSelectExpandedToWorld;

		int team01Flash;
		int team02Flash;
		int typeSelectFlash;
		int deployFlash;
		int guardFlash;

		[ObjectCreator.UseCtor]
		public RA2CommandBarLogic(Widget widget, ModData modData, World world, WorldRenderer worldRenderer)
		{
			this.world = world;
			this.worldRenderer = worldRenderer;
			this.modData = modData;
			root = widget.Parent ?? widget;

			var barStrip = root.GetOrNull("BAR_STRIP");
			var barBody = root.GetOrNull("BAR_BODY");
			var barRcap = root.GetOrNull("BAR_RCAP");
			var thumbOpen = root.GetOrNull<ButtonWidget>("BAR_THUMB_OPEN");
			var thumbClosed = root.GetOrNull<ButtonWidget>("BAR_THUMB_CLOSED");
			var viewportArea = root.GetOrNull("WORLD_VIEWPORT_AREA");

			var team01Button = widget.GetOrNull<RA2CommandBarButtonWidget>("TEAM_01");
			var team02Button = widget.GetOrNull<RA2CommandBarButtonWidget>("TEAM_02");
			var selectTypeButton = widget.GetOrNull<RA2CommandBarButtonWidget>("SELECT_TYPE");
			var deployButton = widget.GetOrNull<RA2CommandBarButtonWidget>("DEPLOY");
			var guardButton = widget.GetOrNull<RA2CommandBarButtonWidget>("GUARD");
			var planningButton = widget.GetOrNull<RA2CommandBarButtonWidget>("PLANNING_MODE");
			var beaconButton = widget.GetOrNull<RA2CommandBarButtonWidget>("BEACON");

			void SetBarOpen(bool open)
			{
				if (barOpen == open)
					return;

				barOpen = open;
				if (barStrip != null) barStrip.Visible = open;
				if (barBody != null) barBody.Visible = open;
				if (barRcap != null) barRcap.Visible = open;
				if (thumbOpen != null) thumbOpen.Visible = open;
				if (thumbClosed != null) thumbClosed.Visible = !open;
				widget.Visible = open;

				if (viewportArea != null)
					viewportArea.Bounds.Height += open ? -BarHeight : BarHeight;
			}

			if (thumbOpen != null)
			{
				thumbOpen.Visible = true;
				thumbOpen.IsDisabled = () => world.IsGameOver;
				thumbOpen.OnClick = () => SetBarOpen(false);
			}

			if (thumbClosed != null)
			{
				thumbClosed.Visible = false;
				thumbClosed.IsDisabled = () => world.IsGameOver;
				thumbClosed.OnClick = () => SetBarOpen(true);
			}

			BindTeamButton(team01Button, 0, () => team01Flash = 2, () => team01Flash > 0);
			BindTeamButton(team02Button, 1, () => team02Flash = 2, () => team02Flash > 0);

			if (selectTypeButton != null)
			{
				WidgetUtils.BindButtonIcon(selectTypeButton);
				selectTypeButton.IsDisabled = () => { UpdateStateIfNecessary(); return world.IsGameOver || selectedActors.Length == 0; };
				selectTypeButton.IsHighlighted = () => typeSelectFlash > 0;
				selectTypeButton.OnClick = () =>
				{
					typeSelectFlash = 2;
					PerformTypeSelect();
				};
				selectTypeButton.OnKeyPress = _ =>
				{
					if (!selectTypeButton.IsDisabled())
						selectTypeButton.OnClick();
				};
			}

			if (deployButton != null)
			{
				WidgetUtils.BindButtonIcon(deployButton);
				deployButton.IsDisabled = () =>
				{
					UpdateStateIfNecessary();
					if (world.IsGameOver)
						return true;

					var queued = Game.GetModifierKeys().HasModifier(Modifiers.Shift);
					return !selectedDeploys.Any(pair => pair.Trait.CanIssueDeployOrder(pair.Actor, queued));
				};
				deployButton.IsHighlighted = () => deployFlash > 0;
				deployButton.OnClick = () =>
				{
					deployFlash = 2;
					var queued = Game.GetModifierKeys().HasModifier(Modifiers.Shift);
					PerformDeployOrderOnSelection(queued);
				};
				deployButton.OnKeyPress = _ =>
				{
					if (!deployButton.IsDisabled())
						deployButton.OnClick();
				};
			}

			if (guardButton != null)
			{
				WidgetUtils.BindButtonIcon(guardButton);
				guardButton.IsDisabled = () => { UpdateStateIfNecessary(); return world.IsGameOver || guardDisabled; };
				guardButton.IsHighlighted = () => guardFlash > 0;
				guardButton.OnClick = () =>
				{
					guardFlash = 2;
					PerformAreaGuardOnSelection();
				};
				guardButton.OnKeyPress = _ =>
				{
					if (!guardButton.IsDisabled())
						guardButton.OnClick();
				};
			}

			if (planningButton != null)
			{
				WidgetUtils.BindButtonIcon(planningButton);
				planningButton.IsDisabled = () => { UpdateStateIfNecessary(); return world.IsGameOver || waypointModeDisabled; };
				planningButton.IsHighlighted = () => !planningButton.IsDisabled() && IsPlanningModeActive();

				planningButton.OnClick = () => TogglePlanningMode(planningButton);
				planningButton.OnKeyPress = _ => TogglePlanningMode(planningButton);
			}

			if (beaconButton != null)
			{
				WidgetUtils.BindButtonIcon(beaconButton);

				bool CanPlaceBeacon()
				{
					if (world.IsGameOver || world.LocalPlayer == null || world.LocalPlayer.Spectating || world.IsReplay)
						return false;

					var placeBeacon = world.LocalPlayer.PlayerActor.TraitOrDefault<PlaceBeacon>();
					return placeBeacon == null || placeBeacon.CanPlaceBeacon;
				}

				beaconButton.IsDisabled = () => !CanPlaceBeacon();
				beaconButton.IsHighlighted = () => world.OrderGenerator is BeaconOrderGenerator;
				beaconButton.OnClick = () =>
				{
					if (CanPlaceBeacon())
						world.ToggleInputMode<BeaconOrderGenerator>();
				};
				beaconButton.OnKeyPress = _ => beaconButton.OnClick();
			}

			// Handle all command bar hotkeys on a sibling LogicKeyListener so hotkeys
			// continue working even when the bottom command bar is collapsed (matching classic RA2).
			var keyListener = root.GetOrNull<LogicKeyListenerWidget>("COMMAND_BAR_KEYS")
				?? widget.GetOrNull<LogicKeyListenerWidget>("MODIFIER_OVERRIDES");
			if (keyListener != null)
			{
				var selectTypeKey = modData.Hotkeys["SelectUnitsByType"];
				var deployKey = modData.Hotkeys["Deploy"];
				var guardKey = modData.Hotkeys["Guard"];
				var planningKey = modData.Hotkeys["PlanningMode"];
				var beaconKey = modData.Hotkeys["PlaceBeacon"];
				var scatterKey = modData.Hotkeys["Scatter"];
				var stopKey = modData.Hotkeys["Stop"];
				var attackMoveKey = modData.Hotkeys["AttackMove"];

				keyListener.AddHandler(e =>
				{
					if (world.IsGameOver)
						return false;

					if (e.Event == KeyInputEvent.Down && !e.IsRepeat)
					{
						var eNoShift = e;
						eNoShift.Modifiers &= ~Modifiers.Shift;

						if (selectTypeButton != null && selectTypeKey.IsActivatedBy(e))
						{
							if (!selectTypeButton.IsDisabled())
								selectTypeButton.OnClick();
							return true;
						}

						if (deployButton != null && (deployKey.IsActivatedBy(e) || (e.Modifiers.HasModifier(Modifiers.Shift) && deployKey.IsActivatedBy(eNoShift))))
						{
							if (!deployButton.IsDisabled())
								deployButton.OnClick();
							return true;
						}

						if (guardButton != null && (guardKey.IsActivatedBy(e) || (e.Modifiers.HasModifier(Modifiers.Shift) && guardKey.IsActivatedBy(eNoShift))))
						{
							if (!guardButton.IsDisabled())
								guardButton.OnClick();
							return true;
						}

						if (planningButton != null && planningKey.IsActivatedBy(e))
						{
							if (!planningButton.IsDisabled())
								planningButton.OnClick();
							return true;
						}

						if (beaconButton != null && beaconKey.IsActivatedBy(e))
						{
							if (!beaconButton.IsDisabled())
								beaconButton.OnClick();
							return true;
						}

						if (scatterKey.IsActivatedBy(e))
						{
							UpdateStateIfNecessary();
							if (!scatterDisabled)
							{
								PerformKeyboardOrderOnSelection(a => new Order("Scatter", a, false));
								if (selectedActors.Length > 0)
									Game.Sound.PlayNotification(world.Map.Rules, world.LocalPlayer, "Sounds", "CommandBar", null);
								return true;
							}
						}

						if (stopKey.IsActivatedBy(e))
						{
							UpdateStateIfNecessary();
							if (!stopDisabled)
							{
								PerformKeyboardOrderOnSelection(a => new Order("Stop", a, false));
								if (selectedActors.Length > 0)
									Game.Sound.PlayNotification(world.Map.Rules, world.LocalPlayer, "Sounds", "CommandBar", null);
								return true;
							}
						}
					}

					var eNoMods = e;
					eNoMods.Modifiers &= ~(Modifiers.Ctrl | Modifiers.Shift);
					if (attackMoveKey.IsActivatedBy(eNoMods))
					{
						UpdateStateIfNecessary();
						if (!attackMoveDisabled)
						{
							if (world.OrderGenerator is not AttackMoveOrderGenerator)
								world.OrderGenerator = new AttackMoveOrderGenerator(selectedActors, Game.Settings.Game.MouseButtonPreference.Action);
							return true;
						}
					}

					return false;
				});
			}
		}

		void TogglePlanningMode(RA2CommandBarButtonWidget planningButton)
		{
			if (planningButton.IsDisabled())
				return;

			if (IsPlanningModeActive())
			{
				world.CancelInputMode();
				Game.Sound.PlayNotification(world.Map.Rules, world.LocalPlayer, "Sounds", "PlanningModeEnd", null);
			}
			else
			{
				world.CancelInputMode();
				Game.Sound.PlayNotification(world.Map.Rules, world.LocalPlayer, "Sounds", "PlanningModeStart", null);
				world.OrderGenerator = world.OrderGenerator is UnitOrderGenerator generator
					? generator.CreateWaypointOrderGenerator()
					: new RA2UnitOrderGenerator().CreateWaypointOrderGenerator();
			}
		}

		void BindTeamButton(RA2CommandBarButtonWidget button, int group, Action triggerFlash, Func<bool> isFlashing)
		{
			if (button == null)
				return;

			WidgetUtils.BindButtonIcon(button);

			button.IsDisabled = () =>
			{
				UpdateStateIfNecessary();
				if (world.IsGameOver)
					return true;

				return GetTeamMembers(group).Count == 0 && selectedActors.Length == 0;
			};

			button.IsHighlighted = () =>
			{
				if (isFlashing())
					return true;

				var members = GetTeamMembers(group);
				return members.Count > 0 && IsTeamFullySelected(members);
			};

			// Left-click: Empty -> Create; Not all selected -> Select (or Center on double-click);
			// Already all selected -> Center camera.
			button.OnClick = () =>
			{
				UpdateStateIfNecessary();
				triggerFlash();

				var members = GetTeamMembers(group);
				if (members.Count == 0)
				{
					if (selectedActors.Length > 0)
						world.ControlGroups.CreateControlGroup(group);
					return;
				}

				world.CancelInputMode();

				if (IsTeamFullySelected(members))
				{
					worldRenderer.Viewport.Center(members);
					lastTeamClickGroup = group;
					lastTeamClickTick = world.WorldTick;
					return;
				}

				var isDoubleClick = lastTeamClickGroup == group && (world.WorldTick - lastTeamClickTick) < TeamDoubleClickTicks;
				world.ControlGroups.SelectControlGroup(group);
				if (isDoubleClick)
					worldRenderer.Viewport.Center(members);

				lastTeamClickGroup = group;
				lastTeamClickTick = world.WorldTick;
			};

			// Right-click: Disband/clear team.
			button.OnRightClick = () =>
			{
				var members = GetTeamMembers(group);
				foreach (var a in members)
					world.ControlGroups.RemoveFromControlGroup(a);

				triggerFlash();
			};
		}

		List<Actor> GetTeamMembers(int group)
		{
			if (world.LocalPlayer == null || group < 0 || group >= world.ControlGroups.Groups.Length)
				return new List<Actor>();

			return world.ControlGroups.GetActorsInControlGroup(group)
				.Where(a => !a.IsDead && a.IsInWorld && a.Owner == world.LocalPlayer)
				.ToList();
		}

		bool IsTeamFullySelected(List<Actor> members)
		{
			if (members.Count == 0)
				return false;

			foreach (var m in members)
				if (!world.Selection.Contains(m))
					return false;

			return true;
		}

		void PerformTypeSelect()
		{
			UpdateStateIfNecessary();
			if (selectedActors.Length == 0)
				return;

			var players = SelectionUtils.GetPlayersToIncludeInSelection(world);
			var classes = selectedActors
				.Select(a => a.TraitOrDefault<ISelectable>()?.Class)
				.Where(c => c != null)
				.ToHashSet();
			if (classes.Count == 0)
				return;

			List<Actor> newSelection;
			if (!typeSelectExpandedToWorld)
			{
				var onScreen = SelectionUtils.SelectActorsOnScreen(world, worldRenderer, classes, players).ToList();
				var hasUnselectedOnScreen = onScreen.Any(a => !world.Selection.Contains(a));
				if (hasUnselectedOnScreen)
					newSelection = onScreen;
				else
				{
					typeSelectExpandedToWorld = true;
					newSelection = SelectionUtils.SelectActorsInWorld(world, classes, players).ToList();
				}
			}
			else
				newSelection = SelectionUtils.SelectActorsInWorld(world, classes, players).ToList();

			world.CancelInputMode();
			world.Selection.Combine(world, newSelection, true, false);
		}

		static bool HasAttackMoveTrait(Actor a)
		{
			return a.Info.TraitInfos<TraitInfo>().Any(t => t.GetType().Name == "AttackMoveInfo");
		}

		void PerformAreaGuardOnSelection()
		{
			UpdateStateIfNecessary();

			var orders = new List<Order>(selectedActors.Length);
			foreach (var a in selectedActors)
			{
				if (HasAttackMoveTrait(a))
					orders.Add(new Order("AttackMove", a, Target.FromCell(world, a.Location), false));
				else if (a.Info.HasTraitInfo<IMoveInfo>() && a.Info.HasTraitInfo<AutoTargetInfo>())
					orders.Add(new Order("Stop", a, false));
			}

			foreach (var o in orders)
				world.IssueOrder(o);

			if (orders.Count > 0)
			{
				Game.Sound.PlayNotification(world.Map.Rules, world.LocalPlayer, "Sounds", "CommandBar", null);
				orders.ToArray().PlayVoiceForOrders();
			}
		}

		bool IsPlanningModeActive()
		{
			if (world.OrderGenerator is RA2UnitOrderGenerator ra2Gen && ra2Gen.IsPlanning)
				return true;

			if (world.OrderGenerator is ForceModifiersOrderGenerator fmog && fmog.Modifiers.HasFlag(Modifiers.Shift))
				return true;

			return world.OrderGenerator is UnitOrderGenerator && Game.GetModifierKeys().HasFlag(Modifiers.Shift);
		}

		public override void Tick()
		{
			if (team01Flash > 0) team01Flash--;
			if (team02Flash > 0) team02Flash--;
			if (typeSelectFlash > 0) typeSelectFlash--;
			if (deployFlash > 0) deployFlash--;
			if (guardFlash > 0) guardFlash--;

			base.Tick();
		}

		bool HasStaleSelectedActor()
		{
			for (var i = 0; i < selectedActors.Length; i++)
			{
				var a = selectedActors[i];
				if (a.Disposed || !a.IsInWorld || a.IsDead || a.Owner != world.LocalPlayer)
					return true;
			}

			return false;
		}

		void UpdateStateIfNecessary()
		{
			if (selectionHash == world.Selection.Hash && !HasStaleSelectedActor())
				return;

			typeSelectExpandedToWorld = false;

			selectedActors = world.Selection.Actors
				.Where(a => !a.Disposed && a.IsInWorld && !a.IsDead && a.Owner == world.LocalPlayer)
				.ToArray();

			attackMoveDisabled = !selectedActors.Any(a => HasAttackMoveTrait(a) && a.Info.HasTraitInfo<AutoTargetInfo>());
			guardDisabled = !selectedActors.Any(a => HasAttackMoveTrait(a) || (a.Info.HasTraitInfo<IMoveInfo>() && a.Info.HasTraitInfo<AutoTargetInfo>()));
			scatterDisabled = !selectedActors.Any(a => a.Info.HasTraitInfo<IMoveInfo>());

			selectedDeploys = selectedActors
				.SelectMany(a => a.TraitsImplementing<IIssueDeployOrder>()
					.Select(d => new TraitPair<IIssueDeployOrder>(a, d)))
				.ToArray();

			var cbbInfos = selectedActors.Select(a => a.Info.TraitInfoOrDefault<CommandBarBlacklistInfo>()).ToArray();
			stopDisabled = !cbbInfos.Any(i => i == null || !i.DisableStop);
			waypointModeDisabled = !cbbInfos.Any(i => i == null || !i.DisableWaypointMode);

			selectionHash = world.Selection.Hash;
		}

		void PerformKeyboardOrderOnSelection(Func<Actor, Order> f)
		{
			UpdateStateIfNecessary();

			var orders = selectedActors
				.Select(f)
				.ToArray();

			foreach (var o in orders)
				world.IssueOrder(o);

			orders.PlayVoiceForOrders();
		}

		void PerformDeployOrderOnSelection(bool queued)
		{
			UpdateStateIfNecessary();

			var group = selectedDeploys.Select(pair => pair.Trait).OfType<GrantConditionOnDeploy>()
				.Where(deploy => deploy.Info.DeployAsGroup);
			var fromState = group.All(deploy => deploy.DeployState == DeployState.Deployed)
				? DeployState.Deployed : DeployState.Undeployed;

			var orders = selectedDeploys
				.Where(pair => pair.Trait.CanIssueDeployOrder(pair.Actor, queued))
				.Where(pair => pair.Trait is not GrantConditionOnDeploy { Info: { DeployAsGroup: true } } deploy || deploy.DeployState == fromState)
				.Select(pair => pair.Trait.IssueDeployOrder(pair.Actor, queued))
				.Where(d => d != null)
				.ToArray();

			foreach (var o in orders)
				world.IssueOrder(o);

			orders.PlayVoiceForOrders();
		}
	}
}
