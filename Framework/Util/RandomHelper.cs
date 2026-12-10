/*
 * Copyright (C) 2012-2020 CypherCore <http://github.com/CypherCore>
 * 
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <http://www.gnu.org/licenses/>.
 */
using System;
using System.Buffers.Binary;
using System.Security.Cryptography;

public class RandomHelper
{
    private static uint NextUInt32()
    {
        Span<byte> buf = stackalloc byte[4];
        RandomNumberGenerator.Fill(buf);
        return BinaryPrimitives.ReadUInt32LittleEndian(buf);
    }

    private static ulong NextUInt64()
    {
        Span<byte> buf = stackalloc byte[8];
        RandomNumberGenerator.Fill(buf);
        return BinaryPrimitives.ReadUInt64LittleEndian(buf);
    }

    private static uint NextUInt32Bounded(ulong exclusiveRange)
    {
        if (exclusiveRange <= 1)
            return 0;

        ulong limit = ulong.MaxValue - (ulong.MaxValue % exclusiveRange);
        ulong sample;
        do
        {
            sample = NextUInt64();
        } while (sample >= limit);

        return (uint)(sample % exclusiveRange);
    }

    /// <summary>
    /// Returns a random number between 0.0 and 1.0.
    /// </summary>
    /// <returns></returns>
    public static double NextDouble()
    {
        return (NextUInt64() >> 11) * (1.0 / (1UL << 53));
    }

    /// <summary>
    /// Returns a nonnegative random number.
    /// </summary>
    /// <returns></returns>
    public static uint Rand32()
    {
        return NextUInt32();
    }

    /// <summary>
    /// Returns a nonnegative random number less than the specified maximum.
    /// </summary>
    /// <param name="maxValue"></param>
    /// <returns></returns>
    public static uint Rand32(dynamic maxValue)
    {
        long max = Convert.ToInt64(maxValue);
        if (max <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxValue), "maxValue must be positive.");
        if (max > (long)uint.MaxValue + 1)
            max = (long)uint.MaxValue + 1;

        return NextUInt32Bounded((ulong)max);
    }

    /// <summary>
    /// Returns a random number within a specified range.
    /// </summary>
    /// <param name="minValue"></param>
    /// <param name="maxValue"></param>
    /// <returns></returns>
    public static int IRand(int minValue, int maxValue)
    {
        if (minValue > maxValue)
            throw new ArgumentOutOfRangeException(nameof(minValue), "minValue must be <= maxValue.");
        if (minValue == maxValue)
            return minValue;

        return RandomNumberGenerator.GetInt32(minValue, maxValue);
    }

    public static uint URand(dynamic minValue, dynamic maxValue)
    {
        long min = Convert.ToInt64(minValue);
        long max = Convert.ToInt64(maxValue);
        if (min < 0 || max < min || max > (long)uint.MaxValue + 1)
            throw new ArgumentOutOfRangeException(nameof(maxValue), "Range must satisfy 0 <= minValue <= maxValue <= uint.MaxValue + 1.");
        if (min == max)
            return (uint)min;

        return (uint)((ulong)min + NextUInt32Bounded((ulong)(max - min)));
    }

    public static float FRand(float min, float max)
    {
        Cypher.Assert(max >= min);
        return (float)(NextDouble() * (max - min) + min);
    }

    /// <summary>
    /// Returns true if rand.Next less then i
    /// </summary>
    /// <param name="i"></param>
    /// <returns></returns>
    public static bool randChance(float i)
    {
        return i > randChance();
    }

    public static double randChance()
    {
        return NextDouble() * 100.0;
    }

    /// <summary>
    /// Fills the elements of a specified array of bytes with random numbers.
    /// </summary>
    /// <param name="buffer"></param>
    public static void NextBytes(byte[] buffer)
    {
        if (buffer == null)
            throw new ArgumentNullException(nameof(buffer));

        RandomNumberGenerator.Fill(buffer);
    }

    public static T RAND<T>(params T[] args)
    {
        if (args == null || args.Length == 0)
            throw new ArgumentException("At least one element is required.", nameof(args));

        int randIndex = RandomNumberGenerator.GetInt32(0, args.Length);
        return args[randIndex];
    }
}

