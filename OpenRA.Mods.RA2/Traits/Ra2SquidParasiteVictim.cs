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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("RA2 1.006 ParasiteClass naval host: " +
		"allows Giant Squid to grapple, paralyze, rock, crush, and cull this ship on water, and be knocked off by Sonic or healing.")]
	public sealed class Ra2SquidParasiteVictimInfo : TraitInfo, Requires<HealthInfo>
	{
		[GrantedConditionReference]
		[Desc("Condition granted to this ship while grabbed by a Giant Squid (pauses Mobile and switches targetability).")]
		public readonly string GrabbedCondition = "squid-grabbed";

		[Desc("DamageType that immediately knocks off the Giant Squid (RA2 Warhead.Sonic=yes).")]
		public readonly string SonicDamageType = "Sonic";

		[Desc("Tentacle grapple sprite image (RA2 art.ini [SQDG], 240 frames = 3 stages x 8 facings x 10 frames).")]
		public readonly string GrappleImage = "sqdg";

		[Desc("Sequence name on GrappleImage containing all 240 frames.")]
		public readonly string GrappleSequence = "idle";

		[Desc("Player palette prefix for the Squid's clinging tentacles (art.ini AltPalette=yes).")]
		public readonly string GrapplePalette = "player";

		[Desc("Explosion image and sequence for water splashes spawned during grapple.")]
		public readonly string SplashImage = "explosion";

		public readonly string SplashSequence = "small_watersplash";

		[Desc("Condition granted to the released Giant Squid for 3 * Weapon.ROF cooldown frames.")]
		public readonly string SquidCooldownCondition = "squid-cooldown";

		[Desc("RA2 1.006 [SQD] SuppressionThreshold=250: external damage > threshold pauses grapple for (2*dmg - threshold) ticks.")]
		public readonly int SuppressionThreshold = 250;

		public override object Create(ActorInitializer init) => new Ra2SquidParasiteVictim(init.Self, this);
	}

	public sealed class Ra2SquidParasiteVictim : ITick, INotifyDamage, INotifyKilled, INotifyRemovedFromWorld, IRender, ISync
	{
		readonly Ra2SquidParasiteVictimInfo info;
		readonly Health health;
		readonly Mobile mobile;
		readonly IFacing facing;
		readonly ISpriteSequence grappleSequence;

		public Actor AttachedSquid => attachedSquid;

		Actor attachedSquid;
		int grabbedConditionToken = Actor.InvalidConditionToken;

		[Sync]
		int state;

		[Sync]
		int grappleFrame;

		[Sync]
		int grappleDelay;

		[Sync]
		int crushDamage;

		[Sync]
		int rofFrames;

		[Sync]
		bool culling;

		[Sync]
		bool squidIsElite;

		[Sync]
		int currentRollAngle;

		[Sync]
		int suppressionTicks;

		public bool IsGrabbed => attachedSquid != null;
		public int SuppressionTicks => suppressionTicks;
		public WAngle CurrentRoll => new(currentRollAngle & 1023);

		public Ra2SquidParasiteVictim(Actor self, Ra2SquidParasiteVictimInfo info)
		{
			this.info = info;
			health = self.Trait<Health>();
			mobile = self.TraitOrDefault<Mobile>();
			facing = self.TraitOrDefault<IFacing>();

			if (!string.IsNullOrEmpty(info.GrappleImage)
				&& self.World.Map.Sequences.Images.Contains(info.GrappleImage)
				&& self.World.Map.Sequences.HasSequence(info.GrappleImage, info.GrappleSequence))
				grappleSequence = self.World.Map.Sequences.GetSequence(info.GrappleImage, info.GrappleSequence);
		}

		public bool TryAttach(Actor self, Actor squid, int damage, int weaponRofFrames, bool enableCulling, bool isElite)
		{
			if (attachedSquid != null || self.IsDead || !self.IsInWorld || squid == null || squid.IsDead || !squid.IsInWorld)
				return false;

			if (!IsOnWater(self))
				return false;

			attachedSquid = squid;
			crushDamage = Math.Max(1, damage);
			rofFrames = Math.Max(1, weaponRofFrames);
			culling = enableCulling;
			squidIsElite = isElite;
			state = 1;
			grappleFrame = 0;
			grappleDelay = 0;
			currentRollAngle = 0;
			suppressionTicks = 0;

			if (!string.IsNullOrEmpty(info.GrabbedCondition) && grabbedConditionToken == Actor.InvalidConditionToken)
				grabbedConditionToken = self.GrantCondition(info.GrabbedCondition);

			SpawnLungeAnim(self, squid);

			// Cancel any active movement on the ship and limbo the Giant Squid.
			self.CancelActivity();
			squid.CancelActivity();
			self.World.AddFrameEndTask(w =>
			{
				if (squid.IsInWorld)
					w.Remove(squid);
			});

			return true;
		}

		static readonly string[] LungeDirectionSequences =
		{
			"lunge_n", "lunge_nw", "lunge_w", "lunge_sw",
			"lunge_s", "lunge_se", "lunge_e", "lunge_ne"
		};

		void SpawnLungeAnim(Actor self, Actor squid)
		{
			if (string.IsNullOrEmpty(info.GrappleImage))
				return;

			var delta = self.CenterPosition - squid.CenterPosition;
			var yaw = delta.HorizontalLengthSquared > 0 ? delta.Yaw : (squid.TraitOrDefault<IFacing>()?.Facing ?? WAngle.Zero);
			var dirIndex = ((yaw.Angle + 64) / 128) & 7;
			var seq = LungeDirectionSequences[dirIndex];
			if (!self.World.Map.Sequences.Images.Contains(info.GrappleImage)
				|| !self.World.Map.Sequences.HasSequence(info.GrappleImage, seq))
				return;

			var pos = self.CenterPosition;
			var palette = info.GrapplePalette + squid.Owner.InternalName;
			self.World.AddFrameEndTask(w => w.Add(new SpriteEffect(pos, w, info.GrappleImage, seq, palette)));
		}

		static bool IsOnWater(Actor actor)
		{
			var map = actor.World.Map;
			var cell = map.CellContaining(actor.CenterPosition);
			return map.Contains(cell) && map.GetTerrainInfo(cell).Type == "Water";
		}

		bool AdvanceGrapple(int delayLimit)
		{
			// RA2 1.006 ParasiteClass::UpdateGrapple:
			// state 1: delay=3 ticks x 10 steps (0..9); states 2/3: delay=4 ticks x 10 steps (0..9).
			if (++grappleDelay < delayLimit)
				return false;

			grappleDelay = 0;
			if (++grappleFrame > 9)
			{
				grappleFrame = 9;
				return true;
			}

			return false;
		}

		void ITick.Tick(Actor self)
		{
			if (attachedSquid == null)
				return;

			if (self.IsDead || !self.IsInWorld || attachedSquid.IsDead)
			{
				ReleaseSquid(self, stunned: false);
				return;
			}

			// if victim leaves water, immediately detach.
			if (!IsOnWater(self))
			{
				ReleaseSquid(self, stunned: true);
				return;
			}

			// ParasiteClass::SuppressionTimer pauses grapple cycle while suppressed.
			if (suppressionTicks > 0)
			{
				suppressionTicks--;
				return;
			}

			switch (state)
			{
				case 1:
					currentRollAngle = 0;
					if (AdvanceGrapple(3))
					{
						state = self.World.SharedRandom.Next(2) == 0 ? 3 : 2;
						grappleFrame = 0;
						grappleDelay = 0;
						SpawnHullSplashes(self, 3);
					}
					break;

				case 2:
				case 3:
					var sign = state == 2 ? -1.0 : 1.0;
					// Roll = sin(grappleFrame * sign * pi/10) * (pi/4) = +-128 WAngle (+-45 deg).
					var rollRad = Math.Sin(grappleFrame * sign * (Math.PI / 10.0)) * (Math.PI / 4.0);
					currentRollAngle = (int)Math.Round(rollRad * (512.0 / Math.PI));

					if (AdvanceGrapple(4))
					{
						state = 4;
						grappleFrame = 0;
						grappleDelay = 0;
					}
					break;

				case 4:
					currentRollAngle = 0;
					SpawnHullSplashes(self, 3);

					// ParasitePlus Culling=yes -> instant drag-under if Red (or Yellow when Elite).
					var shouldCull = culling && (health.DamageState >= DamageState.Critical ||
						(squidIsElite && health.DamageState >= DamageState.Heavy));
					if (shouldCull)
					{
						var squid = attachedSquid;
						ReleaseSquid(self, stunned: false);
						self.InflictDamage(squid, new Damage(health.HP + 1));
						return;
					}

					var attacker = attachedSquid;
					self.InflictDamage(attacker, new Damage(crushDamage));
					if (self.IsDead || attachedSquid == null)
					{
						if (attachedSquid != null)
							ReleaseSquid(self, stunned: false);
						return;
					}

					state = self.World.SharedRandom.Next(2) == 0 ? 3 : 2;
					grappleFrame = 0;
					grappleDelay = 0;
					SpawnHullSplashes(self, 3);
					break;

				default:
					ReleaseSquid(self, stunned: true);
					break;
			}
		}

		void SpawnHullSplashes(Actor self, int count)
		{
			if (string.IsNullOrEmpty(info.SplashImage)
				|| !self.World.Map.Sequences.Images.Contains(info.SplashImage)
				|| !self.World.Map.Sequences.HasSequence(info.SplashImage, info.SplashSequence))
				return;

			var yaw = facing?.Facing ?? WAngle.Zero;
			var cos = yaw.Cos();
			var sin = yaw.Sin();
			for (var i = 0; i < count; i++)
			{
				// 128, 0, +128 leptons along ship hull (512, 0, +512 WDist).
				var along = (i - 1) * 512;
				var dx = -sin * along / 1024;
				var dy = -cos * along / 1024;
				var pos = self.CenterPosition + new WVec(dx, dy, 0);
				self.World.AddFrameEndTask(w => w.Add(new SpriteEffect(pos, w, info.SplashImage, info.SplashSequence, "effect")));
			}
		}

		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			if (attachedSquid == null)
				return;

			// Warhead.Sonic=yes immediately knocks off the Giant Squid and stops allied attacker targeting this ship.
			if (!string.IsNullOrEmpty(info.SonicDamageType) && e.Damage.DamageTypes.Contains(info.SonicDamageType))
			{
				ReleaseSquid(self, stunned: true);
				if (e.Attacker != null && !e.Attacker.IsDead && e.Attacker.Owner.IsAlliedWith(self.Owner))
					e.Attacker.CancelActivity();
				return;
			}

			// Healing (*damage < 0, e.g., Shipyard repair / Repair IFV) immediately knocks off parasite.
			if (e.Damage.Value < 0)
			{
				ReleaseSquid(self, stunned: true);
				return;
			}

			// external damage > SuppressionThreshold (250) sets SuppressionTimer = 2*damage - threshold.
			if (info.SuppressionThreshold > 0 && e.Attacker != attachedSquid && e.Damage.Value > info.SuppressionThreshold)
			{
				var duration = e.Damage.Value * 2 - info.SuppressionThreshold;
				if (duration > suppressionTicks)
					suppressionTicks = duration;
			}
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			if (attachedSquid != null)
				ReleaseSquid(self, stunned: false);
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			if (attachedSquid != null)
				ReleaseSquid(self, stunned: false);
		}

		public void ReleaseSquid(Actor self, bool stunned)
		{
			var squid = attachedSquid;
			if (squid == null)
				return;

			attachedSquid = null;
			state = 0;
			grappleFrame = 0;
			grappleDelay = 0;
			currentRollAngle = 0;
			suppressionTicks = 0;

			if (grabbedConditionToken != Actor.InvalidConditionToken)
				grabbedConditionToken = self.RevokeCondition(grabbedConditionToken);

			if (squid.IsDead)
				return;

			var exitCell = FindExitWaterCell(self, squid);
			var cooldownTicks = stunned ? rofFrames * 3 : 0;
			var campaign = self.World.WorldActor.TraitOrDefault<Campaign.RA2CampaignEngine>();
			campaign?.RegisterPendingSquidRelease(squid);
			self.World.AddFrameEndTask(w =>
			{
				campaign?.UnregisterPendingSquidRelease(squid);
				if (squid.IsDead || squid.IsInWorld)
					return;

				var squidMobile = squid.TraitOrDefault<Mobile>();
				if (squidMobile != null)
				{
					squidMobile.SetPosition(squid, exitCell);
					squidMobile.SetCenterPosition(squid, w.Map.CenterOfCell(exitCell));
				}

				w.Add(squid);
				if (cooldownTicks > 0 && !string.IsNullOrEmpty(info.SquidCooldownCondition))
				{
					var ext = squid.TraitOrDefault<ExternalCondition>();
					if (ext != null && ext.Info.Condition == info.SquidCooldownCondition)
						ext.GrantCondition(squid, self, cooldownTicks);
					else
					{
						foreach (var ec in squid.TraitsImplementing<ExternalCondition>())
						{
							if (ec.Info.Condition == info.SquidCooldownCondition)
							{
								ec.GrantCondition(squid, self, cooldownTicks);
								break;
							}
						}
					}
				}
			});
		}

		static CPos FindExitWaterCell(Actor victim, Actor squid)
		{
			// perpendicular cell (+-90 deg from ship facing), falling back to nearest passable water cell.
			var world = victim.World;
			var map = world.Map;
			var origin = map.CellContaining(victim.CenterPosition);
			var squidMobile = squid.TraitOrDefault<Mobile>();
			if (squidMobile == null)
				return origin;

			var yaw = victim.TraitOrDefault<IFacing>()?.Facing ?? WAngle.Zero;
			var dirIndex = (((896 - yaw.Angle) * 64 >> 12) + 1 >> 1) & 7;
			var perpDir = dirIndex < 3 ? (dirIndex + 2) & 7 : (dirIndex + 6) & 7;
			var offsets = new[]
			{
				new CVec(0, -1), new CVec(1, -1), new CVec(1, 0), new CVec(1, 1),
				new CVec(0, 1), new CVec(-1, 1), new CVec(-1, 0), new CVec(-1, -1)
			};

			var preferred = origin + offsets[perpDir];
			if (map.ContainsPlayableCell(preferred) && squidMobile.CanEnterCell(preferred, victim, BlockedByActor.All))
				return preferred;

			foreach (var cell in map.FindTilesInAnnulus(origin, 1, 4))
				if (map.ContainsPlayableCell(cell) && squidMobile.CanEnterCell(cell, victim, BlockedByActor.All))
					return cell;

			return origin;
		}

		IEnumerable<IRenderable> IRender.Render(Actor self, WorldRenderer wr)
		{
			if (attachedSquid == null || grappleSequence == null || self.IsDead)
				yield break;

			// frame = grappleFrame + facing8 * 10 + stageOffset (0, 80, 160).
			var stageOffset = state switch
			{
				1 => 0,
				2 => 80,
				_ => 160
			};
			var yaw = facing?.Facing ?? WAngle.Zero;
			var facing8 = (((896 - yaw.Angle) * 64 >> 12) + 1 >> 1) & 7;
			var frame = Math.Clamp(stageOffset + facing8 * 10 + grappleFrame, 0, grappleSequence.Length - 1);
			var sprite = grappleSequence.GetSprite(frame);
			var palette = wr.Palette(info.GrapplePalette + attachedSquid.Owner.InternalName);
			yield return new SpriteRenderable(sprite, self.CenterPosition, WVec.Zero, 64, palette, 1f, 1f, float3.Ones, TintModifiers.None, false);
		}

		IEnumerable<Rectangle> IRender.ScreenBounds(Actor self, WorldRenderer wr) => Array.Empty<Rectangle>();
	}
}
