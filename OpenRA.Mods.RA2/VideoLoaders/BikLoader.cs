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

using System.IO;
using OpenRA.Mods.RA2.FileFormats.Bink;
using OpenRA.Video;

namespace OpenRA.Mods.RA2.VideoLoaders
{
	public class BikLoader : IVideoLoader
	{
		public bool TryParseVideo(Stream s, bool useFramePadding, out IVideo video)
		{
			video = null;

			if (s.Length < 44)
				return false;

			var start = s.Position;
			var sig = s.ReadASCII(4);
			s.Position = start;

			if (sig.Length != 4 || !sig.StartsWith("BIK", System.StringComparison.Ordinal))
				return false;

			video = new BinkVideo(s, useFramePadding);
			return true;
		}
	}
}
