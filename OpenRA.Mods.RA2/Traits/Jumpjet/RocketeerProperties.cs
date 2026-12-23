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
	[ScriptPropertyGroup("Movement")]
	public sealed class RocketeerProperties : ScriptActorProperties, Requires<RocketeerInfo>
	{
		public RocketeerProperties(ScriptContext context, Actor self) : base(context, self) { }
		[ScriptActorPropertyActivity]
		[Desc("Fly within the cell grid using the original Jumpjet locomotor.")]
		public void Move(CPos cell) { Self.QueueActivity(Self.Trait<Rocketeer>().MoveTo(cell)); }
	}
}
