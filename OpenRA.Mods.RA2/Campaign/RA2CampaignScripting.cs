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
using Eluant;
using OpenRA.Scripting;

namespace OpenRA.Mods.RA2.Campaign
{
	[ScriptGlobal("RA2Campaign")]
	public sealed class RA2CampaignGlobal : ScriptGlobal
	{
		readonly RA2CampaignEngine engine;

		public RA2CampaignGlobal(ScriptContext context)
			: base(context)
		{
			engine = context.World.WorldActor.TraitOrDefault<RA2CampaignEngine>();
		}

		[Desc("Returns the active campaign difficulty ('easy', 'normal', or 'hard').")]
		public string Difficulty => engine?.Difficulty.ToString().ToLowerInvariant() ?? "normal";

		[Desc("Returns true if the campaign trigger with the given ID has fired.")]
		public bool HasTriggerFired(string triggerId) => engine != null && engine.HasTriggerFired(triggerId);

		[Desc("Returns true if the campaign local variable is set.")]
		public bool GetLocal(int index) => engine != null && engine.GetLocalVariable(index);

		[Desc("Sets a campaign local variable.")]
		public void SetLocal(int index, bool value) => engine?.SetLocalVariable(index, value);

		[Desc("Resolves a 1.006 CSF string key from campaign.ini.")]
		public string GetCsfString(string key) => engine?.Data?.ResolveCsf(key) ?? key;

		[Desc("Registers a Lua callback invoked whenever a C# campaign trigger fires: func(triggerId, triggerName).")]
		public void OnTriggerFired(LuaFunction func)
		{
			if (engine == null || func == null)
				return;

			var f = (LuaFunction)func.CopyReference();
			engine.OnTriggerFired += (id, name) =>
			{
				try
				{
					using (var a1 = new LuaString(id))
					using (var a2 = new LuaString(name))
						f.Call(a1, a2).Dispose();
				}
				catch (Exception e)
				{
					Context.FatalError(e);
				}
			};
		}

		[Desc("Registers a Lua callback invoked whenever a TextTrigger (Action 11) displays a CSF string: func(csfKey, text).")]
		public void OnTextMessage(LuaFunction func)
		{
			if (engine == null || func == null)
				return;

			var f = (LuaFunction)func.CopyReference();
			engine.OnTextMessage += (key, text) =>
			{
				try
				{
					using (var a1 = new LuaString(key))
					using (var a2 = new LuaString(text))
						f.Call(a1, a2).Dispose();
				}
				catch (Exception e)
				{
					Context.FatalError(e);
				}
			};
		}
		[Desc("Registers a Lua callback invoked whenever the mission ends: func(won).")]
		public void OnMissionEnded(LuaFunction func)
		{
			if (engine == null || func == null)
				return;

			var f = (LuaFunction)func.CopyReference();
			engine.OnMissionEnded += won =>
			{
				try
				{
					f.Call(won ? LuaBoolean.True : LuaBoolean.False).Dispose();
				}
				catch (Exception e)
				{
					Context.FatalError(e);
				}
			};
		}
	}
}
