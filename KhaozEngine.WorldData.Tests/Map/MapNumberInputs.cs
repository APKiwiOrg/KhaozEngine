using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapNumbers;

internal readonly record struct MapNumberInputs(long A, long Da, long B, long Db, long C, long Dc, uint Bits, int Step)
{
    private static readonly (long N, long D)[] Borders =
    [
        (0, 1), (1, 1), (-1, 1), (long.MinValue, 1), (long.MaxValue, 1), (long.MinValue + 1, 1),
        (long.MaxValue - 1, 1), (1, long.MaxValue), (-1, long.MaxValue), (1, long.MaxValue - 1),
        (long.MaxValue - 1, long.MaxValue), (long.MinValue, long.MaxValue), (-3, 2), (3, 2),
        (16777217, 16777216), (16777219, 16777216), (33554431, 16777216), (long.MaxValue, long.MaxValue),
    ];

    private static readonly uint[] FloatBorders =
    [
        0, 0x80000000, 1, 0x80000001, 0x007fffff, 0x00800000, 0x7f800000, 0xff800000, 0x7fc00001,
        0x20800000, 0x20000000, 0x5effffff, 0x5f000000, 0xdf000000, 0x5f000001,
        0x3f800000, 0x3f800001, 0x3f7fffff, 0x7f7fffff,
    ];

    internal static MapNumberInputs Make(string kind, ulong seed, int index)
    {
        ulong state = unchecked(seed + (ulong)index * 0x9e3779b97f4a7c15UL);
        uint raw = kind == "borders" ? FloatBorders[index % FloatBorders.Length] : (uint)Next(ref state);
        string operands = kind == "raw-bits" ? "lattice" : kind;
        var a = Pair(operands, ref state, index);
        var b = Pair(operands, ref state, index + index / Borders.Length);
        var c = Pair(operands, ref state, index * 7 + 2);
        uint bits = kind is "borders" or "raw-bits" ? raw
            : System.BitConverter.SingleToUInt32Bits(new MapExactValue(a.N, a.D).ToSingle());
        return new(a.N, a.D, b.N, b.D, c.N, c.D, bits, index);
    }

    private static (long N, long D) Pair(string kind, ref ulong state, int index)
    {
        ulong a = Next(ref state), b = Next(ref state);
        return kind switch
        {
            "lattice" => ((long)(a % 2097153) - 1048576, (long)(b % 64) + 1),
            "binary32" => FromFloat((uint)a),
            "grid" => ((long)(a % 2097152000001) - 1048576000000, 1048576),
            "full" => (unchecked((long)a), (long)(b >> 1) | 1),
            "borders" => Borders[index % Borders.Length],
            _ => throw new System.ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    private static (long, long) FromFloat(uint bits)
    {
        uint finite = (bits & 0x807fffff) | ((90 + ((bits >> 23) % 68)) << 23);
        var value = MapExactValue.FromSingle(System.BitConverter.UInt32BitsToSingle(finite));
        return (value.Numerator, value.Denominator);
    }

    private static ulong Next(ref ulong state)
    {
        state ^= state >> 12;
        state ^= state << 25;
        state ^= state >> 27;
        return unchecked(state * 2685821657736338717UL);
    }

    internal MapExactValue First => new(A, Da);
    internal MapExactValue Second => new(B, Db);
    internal MapExactValue Third => new(C, Dc);
    internal int Divisor => Step % 67 - 2;
    internal long RawDenominator => (Step % 7) switch { 0 => 0, 1 => -Da, 2 when Step % 19 == 2 => long.MinValue, _ => Da };
}
