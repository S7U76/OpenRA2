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

namespace OpenRA.Mods.Cnc.FileFormats
{
	public class VplReader
	{
		public readonly uint RemapStart;
		public readonly uint RemapEnd;
		public readonly uint SectionCount;
		public readonly byte[] EmbeddedPalette;
		public readonly byte[,] Sections;

		public VplReader(Stream s)
		{
			using (var reader = new BinaryReader(s))
			{
				RemapStart = reader.ReadUInt32();
				RemapEnd = reader.ReadUInt32();
				SectionCount = reader.ReadUInt32();
				reader.ReadUInt32();

				EmbeddedPalette = reader.ReadBytes(768);

				Sections = new byte[SectionCount, 256];
				for (var i = 0; i < SectionCount; i++)
					for (var j = 0; j < 256; j++)
						Sections[i, j] = reader.ReadByte();
			}
		}

		public byte Lookup(int section, byte colorIndex)
		{
			if (section < 0)
				section = 0;
			else if (section >= SectionCount)
				section = (int)SectionCount - 1;

			return Sections[section, colorIndex];
		}
	}
}
