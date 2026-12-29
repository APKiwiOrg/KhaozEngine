using System;

namespace KhaozEngine.MapDoc.Surfaces;

internal readonly record struct MapRingInteger256(Int128 High, UInt128 Low)
{
    internal int Sign => High < 0 ? -1 : High != 0 || Low != 0 ? 1 : 0;

    internal static MapRingInteger256 Product(Int128 value, long factor)
    {
        UInt128 magnitude = value < 0 ? unchecked(0 - (UInt128)value) : (UInt128)value;
        ulong multiplier = factor < 0 ? (ulong)(-(Int128)factor) : (ulong)factor;
        UInt128 lower = (UInt128)unchecked((ulong)magnitude) * multiplier;
        UInt128 upper = (magnitude >> 64) * multiplier;
        UInt128 low = unchecked(lower + (upper << 64));
        Int128 high = (Int128)(upper >> 64) + (low < lower ? 1 : 0);
        return (value < 0) == (factor < 0) ? new(high, low) :
            new(-high - (low != 0 ? 1 : 0), unchecked(0 - low));
    }

    public static MapRingInteger256 operator +(MapRingInteger256 a, MapRingInteger256 b)
    {
        UInt128 low = unchecked(a.Low + b.Low);
        return new(a.High + b.High + (low < a.Low ? 1 : 0), low);
    }
}
