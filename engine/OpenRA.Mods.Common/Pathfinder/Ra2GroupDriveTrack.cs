#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or (at your option) any later version.
 * See COPYING for more information.
 */
#endregion

using System;

namespace OpenRA.Mods.Common.Pathfinder
{
	public struct Ra2GroupDriveTrack
	{
		public interface IPointVisitor
		{
			void Visit(CVec point, int ordinal, WAngle facing);
		}

		const int PointCost = 7;
		const int CellWidth = 256;
		static readonly CVec[] Directions =
		{
			new(0, -1), new(1, -1), new(1, 0), new(1, 1),
			new(0, 1), new(-1, 1), new(-1, 0), new(-1, -1),
		};

		// The high nibble is the track in classic RA2, and the low nibble contains its transforms.
		// Each row of pairs the incoming direction with each possible outgoing direction.
		static readonly byte[] Selectors =
		{
			0x10, 0x38, 0x48, 0x00, 0x00, 0x00, 0x4a, 0x3a,
			0x6f, 0x20, 0x68, 0x58, 0x00, 0x00, 0x00, 0x5f,
			0x4f, 0x3f, 0x13, 0x3b, 0x4b, 0x00, 0x00, 0x00,
			0x00, 0x5c, 0x6c, 0x24, 0x6b, 0x5b, 0x00, 0x00,
			0x00, 0x00, 0x4c, 0x3c, 0x14, 0x3e, 0x4e, 0x00,
			0x00, 0x00, 0x00, 0x59, 0x69, 0x21, 0x6e, 0x5e,
			0x4d, 0x00, 0x00, 0x00, 0x49, 0x39, 0x11, 0x3d,
			0x6d, 0x5d, 0x00, 0x00, 0x00, 0x5a, 0x6a, 0x22,
		};

		static readonly int[] ReleaseOrdinals = { -1, -1, 22, 19, 31, 27 };

		// Endpoint-relative samples in leptons, followed by body heading in 256ths of a revolution.
		static readonly short[][] Tracks =
		{
			new short[]
			{
				0, 245, 0,  0, 234, 0,  0, 223, 0,  0, 212, 0,  0, 201, 0,  0, 190, 0,
				0, 179, 0,  0, 168, 0,  0, 157, 0,  0, 146, 0,  0, 135, 0,  0, 124, 0,
				0, 113, 0,  0, 102, 0,  0, 91, 0,  0, 80, 0,  0, 69, 0,  0, 58, 0,
				0, 47, 0,  0, 36, 0,  0, 25, 0,  0, 14, 0,  0, 3, 0,  0, 0, 0,
			},
			new short[]
			{
				-248, 248, 32,  -240, 240, 32,  -232, 232, 32,  -224, 224, 32,  -216, 216, 32,  -208, 208, 32,
				-200, 200, 32,  -192, 192, 32,  -184, 184, 32,  -176, 176, 32,  -168, 168, 32,  -160, 160, 32,
				-152, 152, 32,  -144, 144, 32,  -136, 136, 32,  -129, 129, 32,  -120, 120, 32,  -112, 112, 32,
				-104, 104, 32,  -96, 96, 32,  -88, 88, 32,  -80, 80, 32,  -72, 72, 32,  -64, 64, 32,
				-56, 56, 32,  -48, 48, 32,  -40, 40, 32,  -32, 32, 32,  -24, 24, 32,  -16, 16, 32,
				-8, 8, 32,  0, 0, 32,
			},
			new short[]
			{
				-256, 501, 0,  -256, 490, 0,  -256, 479, 0,  -256, 468, 0,  -256, 457, 0,  -256, 446, 0,
				-256, 435, 0,  -256, 424, 0,  -256, 413, 0,  -256, 402, 0,  -256, 391, 0,  -256, 383, 0,
				-256, 373, 0,  -256, 363, 0,  -254, 352, 1,  -252, 341, 3,  -250, 332, 4,  -248, 321, 5,
				-245, 311, 7,  -241, 302, 8,  -237, 292, 9,  -233, 282, 11,  -229, 272, 12,  -225, 263, 13,
				-220, 252, 15,  -216, 243, 16,  -212, 236, 17,  -206, 224, 19,  -202, 215, 20,  -195, 207, 21,
				-190, 198, 23,  -183, 186, 24,  -179, 176, 25,  -168, 168, 27,  -160, 160, 28,  -152, 152, 29,
				-144, 144, 31,  -136, 136, 32,  -129, 129, 32,  -120, 120, 32,  -112, 112, 32,  -104, 104, 32,
				-96, 96, 32,  -88, 88, 32,  -80, 80, 32,  -72, 72, 32,  -64, 64, 32,  -56, 56, 32,
				-48, 48, 32,  -40, 40, 32,  -32, 32, 32,  -24, 24, 32,  -16, 16, 32,  -8, 8, 32,
				0, 0, 32,
			},
			new short[]
			{
				-256, 245, 0,  -256, 235, 0,  -256, 224, 0,  -256, 213, 0,  -255, 203, 0,  -253, 192, 0,
				-251, 181, 1,  -249, 171, 1,  -246, 160, 2,  -243, 149, 3,  -240, 139, 4,  -236, 127, 5,
				-232, 117, 8,  -228, 109, 12,  -222, 99, 16,  -219, 90, 20,  -213, 82, 23,  -206, 72, 27,
				-201, 64, 32,  -195, 56, 36,  -186, 48, 39,  -177, 43, 43,  -168, 36, 47,  -160, 32, 51,
				-147, 27, 54,  -135, 23, 57,  -126, 20, 60,  -113, 17, 62,  -104, 13, 63,  -94, 9, 64,
				-84, 6, 64,  -75, 4, 66,  -64, 3, 64,  -53, 2, 64,  -43, 1, 64,  -32, 0, 64,
				-21, 0, 64,  -11, 0, 64,  0, 0, 64,
			},
			new short[]
			{
				-504, -8, 32,  -496, -16, 32,  -488, -24, 32,  -480, -32, 32,  -472, -40, 32,  -464, -48, 32,
				-456, -56, 32,  -448, -64, 32,  -440, -72, 32,  -432, -80, 32,  -424, -88, 32,  -416, -96, 32,
				-408, -104, 32,  -400, -112, 32,  -392, -120, 32,  -385, -127, 32,  -376, -136, 32,  -368, -143, 32,
				-361, -150, 32,  -353, -158, 32,  -344, -166, 32,  -336, -173, 35,  -329, -181, 38,  -322, -188, 41,
				-316, -194, 44,  -306, -199, 47,  -296, -204, 50,  -288, -208, 53,  -277, -211, 56,  -267, -212, 59,
				-256, -213, 62,  -245, -212, 66,  -235, -211, 69,  -225, -208, 72,  -216, -204, 75,  -208, -199, 78,
				-198, -194, 81,  -188, -188, 84,  -181, -181, 87,  -176, -173, 90,  -168, -166, 93,  -160, -158, 96,
				-152, -150, 96,  -144, -143, 96,  -136, -136, 96,  -129, -129, 96,  -120, -120, 96,  -112, -112, 96,
				-104, -104, 96,  -96, -96, 96,  -88, -88, 96,  -80, -80, 96,  -72, -72, 96,  -64, -64, 96,
				-56, -56, 96,  -48, -48, 96,  -40, -40, 96,  -32, -32, 96,  -24, -24, 96,  -16, -16, 96,
				-8, -8, 96,  0, 0, 96,
			},
			new short[]
			{
				-512, 256, 32,  -504, 248, 32,  -496, 240, 32,  -488, 232, 32,  -480, 224, 32,  -472, 216, 32,
				-464, 208, 32,  -456, 200, 32,  -448, 192, 32,  -440, 184, 32,  -432, 176, 32,  -424, 168, 32,
				-416, 160, 32,  -408, 152, 32,  -400, 144, 32,  -392, 136, 32,  -385, 129, 32,  -376, 120, 32,
				-368, 112, 32,  -360, 104, 32,  -352, 96, 32,  -344, 88, 32,  -338, 85, 32,  -328, 78, 35,
				-320, 72, 37,  -311, 66, 40,  -302, 59, 43,  -294, 55, 45,  -285, 50, 48,  -277, 43, 51,
				-267, 38, 53,  -258, 34, 56,  -248, 28, 59,  -238, 25, 61,  -229, 21, 64,  -218, 17, 64,
				-208, 14, 64,  -199, 11, 64,  -189, 9, 64,  -178, 7, 64,  -169, 5, 64,  -158, 3, 64,
				-147, 1, 64,  -137, 0, 64,  -129, 0, 64,  -117, 0, 64,  -107, 0, 64,  -96, 0, 64,
				-85, 0, 64,  -75, 0, 64,  -64, 0, 64,  -53, 0, 64,  -43, 0, 64,  -32, 0, 64,
				-21, 0, 64,  -11, 0, 64,  0, 0, 64,
			},
		};

		readonly short[] samples;
		readonly int flags;
		int ordinal;
		public readonly int ReleaseOrdinal;
		public int Balance { get; private set; }
		public CVec Position { get; private set; }

		static int DirectionIndex(CVec d)
		{
			return d.X switch
			{
				0 => d.Y < 0 ? 0 : d.Y > 0 ? 4 : -1,
				1 => d.Y < 0 ? 1 : d.Y == 0 ? 2 : 3,
				-1 => d.Y > 0 ? 5 : d.Y == 0 ? 6 : 7,
				_ => -1
			};
		}

		public Ra2GroupDriveTrack(CVec first, CVec second, int balance)
			: this()
		{
			var incoming = DirectionIndex(first);
			var outgoing = DirectionIndex(second);
			var selector = Selectors[incoming * 8 + outgoing];
			if (selector < 16)
				selector = Selectors[incoming * 9];

			var track = (selector >> 4) - 1;
			samples = Tracks[track];
			flags = selector & 7;
			ReleaseOrdinal = ReleaseOrdinals[track];
			Balance = balance;
			Position = -(first + (ReleaseOrdinal >= 0 ? second : CVec.Zero)) * CellWidth;
		}

		CVec ReadPoint(int index, out WAngle facing)
		{
			var offset = index * 3;
			var x = samples[offset];
			var y = samples[offset + 1];
			var angle = (int)samples[offset + 2];
			if ((flags & 1) != 0)
			{
				(x, y) = (y, x);
				angle = -angle - 64;
			}

			if ((flags & 2) != 0)
			{
				x = (short)-x;
				angle = -angle;
			}

			if ((flags & 4) != 0)
			{
				y = (short)-y;
				angle = -angle - 128;
			}

			facing = new WAngle(896 - 4 * angle);
			return new CVec(x, y);
		}

		public static CVec CellOffset(CVec position) =>
			new((position.X + CellWidth / 2) >> 8, (position.Y + CellWidth / 2) >> 8);

		public bool Advance<TVisitor>(int budget, TVisitor visit)
			where TVisitor : IPointVisitor
		{
			Balance += budget;
			var last = samples.Length / 3 - 1;
			while (Balance > PointCost)
			{
				Balance -= PointCost;
				if (ordinal == last)
				{
					var distance = Math.Abs(Position.X) + Math.Abs(Position.Y);
					Balance += (int)((1.0 - distance * (1.0 / 11.0)) * PointCost);
					Position = CVec.Zero;
					return true;
				}

				Position = ReadPoint(ordinal, out var facing);
				visit.Visit(Position, ordinal++, facing);
			}

			if (Balance > 0 && ordinal < last)
			{
				var next = ReadPoint(ordinal, out _);
				var remainder = next - Position;
				var ratio = Balance * (1.0 / PointCost);
				var fraction = (float)ratio;
				if (Balance == PointCost || fraction > ratio)
					fraction = MathF.BitDecrement(fraction);

				var partial = Position + new CVec((int)((double)fraction * remainder.X), (int)((double)fraction * remainder.Y));
				var cell = CellOffset(partial);
				if (cell == CellOffset(Position) || cell == CellOffset(next))
					Position = partial;
				else if (Balance > 3)
					Position = next;

				visit.Visit(Position, -1, WAngle.Zero);
			}

			return false;
		}

		public bool Advance(int budget, Action<CVec, int, WAngle> visit)
		{
			Balance += budget;
			var last = samples.Length / 3 - 1;
			while (Balance > PointCost)
			{
				Balance -= PointCost;
				if (ordinal == last)
				{
					var distance = Math.Abs(Position.X) + Math.Abs(Position.Y);
					Balance += (int)((1.0 - distance * (1.0 / 11.0)) * PointCost);
					Position = CVec.Zero;
					return true;
				}

				Position = ReadPoint(ordinal, out var facing);
				visit(Position, ordinal++, facing);
			}

			if (Balance > 0 && ordinal < last)
			{
				var next = ReadPoint(ordinal, out _);
				var remainder = next - Position;
				var ratio = Balance * (1.0 / PointCost);
				var fraction = (float)ratio;
				if (Balance == PointCost || fraction > ratio)
					fraction = MathF.BitDecrement(fraction);

				var partial = Position + new CVec((int)((double)fraction * remainder.X), (int)((double)fraction * remainder.Y));
				var cell = CellOffset(partial);
				if (cell == CellOffset(Position) || cell == CellOffset(next))
					Position = partial;
				else if (Balance > 3)
					Position = next;

				visit(Position, -1, WAngle.Zero);
			}

			return false;
		}
	}
}
