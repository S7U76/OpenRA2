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

using OpenRA.Mods.RA2.Traits;
using OpenRA.Scripting;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Scripting
{
	[ScriptPropertyGroup("Rocketeer")]
	public sealed class RocketeerThreatProperties : ScriptPlayerProperties, Requires<RocketeerPlayerThreatDataInfo>
	{
		public RocketeerThreatProperties(ScriptContext context, Player player) : base(context, player) { }

		[Desc("Records one explicit MakeEnemy contribution for this player's Rocketeer search data. Repeated calls add one each; player relationships stay unchanged.")]
		public void RecordRocketeerMakeEnemy(Player other)
		{
			Player.PlayerActor.Trait<RocketeerPlayerThreatData>().RecordMakeEnemy(other);
		}
	}
}
