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
using System.Buffers.Binary;
using System.Security.Cryptography;
using NUnit.Framework;
using OpenRA.Mods.RA2.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class Ra2MathTablesTest
	{
		static string HashFloats(float[] values)
		{
			var bytes = new byte[values.Length * 4];
			for (var i = 0; i < values.Length; i++)
				BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4, 4), BitConverter.SingleToInt32Bits(values[i]));
			return Convert.ToHexString(SHA256.HashData(bytes));
		}

		static string HashInts(int[] values)
		{
			var bytes = new byte[values.Length * 4];
			for (var i = 0; i < values.Length; i++)
				BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4, 4), values[i]);
			return Convert.ToHexString(SHA256.HashData(bytes));
		}

		static string HashCVecs(CVec[] values)
		{
			var bytes = new byte[values.Length * 4];
			for (var i = 0; i < values.Length; i++)
			{
				BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 4, 2), (short)values[i].X);
				BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 4 + 2, 2), (short)values[i].Y);
			}

			return Convert.ToHexString(SHA256.HashData(bytes));
		}

		[Test]
		public void GeneratedTablesMatchExpectedLengthsBoundariesAndChecksums()
		{
			var sin = Ra2MathTables.BuildSinTable();
			var atan = Ra2MathTables.BuildAtanTable();
			var sqrt = Ra2MathTables.BuildSqrtTable();
			var asin = Ra2MathTables.BuildDefenseAsinTable();
			var tan = Ra2MathTables.BuildRangeCircleTanTable();
			var prism = Ra2MathTables.BuildPrismCellOffsets();

			Assert.That(sin.Length, Is.EqualTo(10240));
			Assert.That(sin[0], Is.EqualTo(0f));
			Assert.That(sin[2048], Is.EqualTo(1f));
			Assert.That(HashFloats(sin), Is.EqualTo("013AFA655AF7D1EA06FB5004276375AB342F83487CFD728305F17C32B0FA3B7E"));

			Assert.That(atan.Length, Is.EqualTo(4097));
			Assert.That(atan[0], Is.EqualTo(0f));
			Assert.That(HashFloats(atan), Is.EqualTo("DC485753CCCE5BA28AC1E4F51D75A89DD6E1CDAE8E69D439A7698F195B4B22F3"));

			Assert.That(sqrt.Length, Is.EqualTo(16384));
			Assert.That(sqrt[0], Is.EqualTo(0));
			Assert.That(HashInts(sqrt), Is.EqualTo("0A03BB84CEAB037AB48004C1BFB0156279A21E7C6FBC6089A052118BFE31A248"));

			Assert.That(asin.Length, Is.EqualTo(4097));
			Assert.That(asin[2048], Is.EqualTo(0f));
			Assert.That(HashFloats(asin), Is.EqualTo("934C1BDC4D0406323A293A17C38A5145C1B452AAB0C1B01884C6280779220971"));

			Assert.That(tan.Length, Is.EqualTo(4096));
			Assert.That(tan[0], Is.EqualTo(0f));
			Assert.That(HashFloats(tan), Is.EqualTo("36C92EEFB4D81528A3D74255ADEF0A848A8F527F555918FFAFFBF96F3AE58B6D"));

			Assert.That(prism.Length, Is.EqualTo(89));
			Assert.That(prism[0], Is.EqualTo(new CVec(0, 0)));
			Assert.That(prism[1], Is.EqualTo(new CVec(1, -1)));
			Assert.That(prism[2], Is.EqualTo(new CVec(0, -1)));
			Assert.That(prism[3], Is.EqualTo(new CVec(-1, -1)));
			Assert.That(HashCVecs(prism), Is.EqualTo("EDA14E41A77C1CCF05A85DB58C3DB6ADF85626E2A0FB1EBFA050ED49ED4E37DD"));
		}
	}
}
