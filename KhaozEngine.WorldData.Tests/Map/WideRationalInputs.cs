using System;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.Tests.WorldData.MapNumbers;

internal readonly record struct WidePart(int Bit, ulong Low, int ExtraBit = -1, bool BelowPower = false)
{
    private static readonly MapWideRational SignBit = MapWideRational.FromDouble(9223372036854775808.0);

    internal MapWideRational Value()
    {
        var low = MapWideRational.From(unchecked((long)(Low & long.MaxValue)));
        if (Low > long.MaxValue) low = low.Add(SignBit);
        if (Bit < 0) return low;
        var leading = Power(Bit);
        if (BelowPower) return leading.Subtract(low);
        if (ExtraBit >= 0) leading = leading.Add(Power(ExtraBit));
        return leading.Add(low);
    }

    private static MapWideRational Power(int bit) => bit < 1024
        ? MapWideRational.FromDouble(Math.ScaleB(1, bit))
        : Power(bit - 1023).Multiply(MapWideRational.FromDouble(Math.ScaleB(1, 1023)));
}

internal readonly record struct WideInput(int Sign, WidePart Numerator, WidePart Denominator)
{
    internal MapWideRational Value()
    {
        var top = Numerator.Value();
        return (Sign < 0 ? top.Negate() : top).Divide(Denominator.Value());
    }
}

internal readonly record struct WideRationalInputs(WideInput A, WideInput B, ulong Binary64, int Index)
{
    private static readonly WideInput[] Borders =
    [
        Fraction(1, 0, 1), Fraction(1, 1, 1), Fraction(-1, 1, 1),
        Fraction(-1, 1UL << 63, 1), Fraction(1, 1UL << 63, 1), Fraction(1, long.MaxValue, 1),
        Fraction(1, 1, long.MaxValue), Fraction(1, 1, 1UL << 63),
        Fraction(1, (1UL << 53) + 3, 1), Fraction(-1, (1UL << 53) + 3, 1),
        Fraction(1, (1UL << 54) - 1, 1), Fraction(1, ulong.MaxValue, ulong.MaxValue - 2),
        new(1, new(1024, 1), new(1024, 3)), new(-1, new(1024, 1), new(1024, 3)),
        new(1, new(1024, 1), new(-1, 1)), new(1, new(-1, 1), new(1074, 0)),
        new(1, new(1024, 1, BelowPower: true), new(-1, 1)), new(1, new(1024, 0), new(-1, 1)),
        new(1, new(-1, 1), new(1024, 1, BelowPower: true)), new(1, new(-1, 1), new(1024, 0)),
    ];

    internal static WideRationalInputs Generate(string kind, ulong seed, int i)
    {
        ulong state = unchecked(seed + (ulong)i * 0x9e3779b97f4a7c15UL);
        ulong a = Next(ref state), b = Next(ref state), c = Next(ref state), d = Next(ref state);
        int sa = (i % 2 == 0) ? 1 : -1, sb = i % 3 == 0 ? -1 : 1;
        WideInput left, right;
        if (kind == "borders")
        {
            left = Borders[i % Borders.Length];
            right = Borders[(i + i / Borders.Length) % Borders.Length];
        }
        else if (kind is "equal-denominator" or "multiple-denominator" or "cancellation")
        {
            int exponent = i % 2 == 0 ? 20 : 129;
            left = new(sa, new(-1, (a & uint.MaxValue) | 1), new(exponent, 0));
            right = kind == "cancellation" ? (i % 3) switch
            {
                0 => left with { Sign = -left.Sign },
                1 => new(left.Sign, left.Denominator, left.Numerator),
                _ => left,
            } : new(sb, new(-1, (c & uint.MaxValue) | 1),
                new(kind == "equal-denominator" ? exponent : exponent + 19, 0));
        }
        else
        {
            int shift = kind switch
            {
                "spill" => 62 + i % 5,
                "bits128" => 127,
                "bits256" => 255,
                "bits512" => 511,
                "large" => 4207,
                _ => -1,
            };
            if (shift >= 0)
            {
                int extra = shift is >= 127 and <= 511 ? shift - 2 - shift / 128 - i % 19 : -1;
                left = new(sa, new(shift, a & uint.MaxValue, extra), new(shift - i % 4, (b & uint.MaxValue) | 1));
                right = new(sb, new(shift - i % 3, c & uint.MaxValue), new(shift - i % 6, (d & uint.MaxValue) | 1));
            }
            else
            {
                bool word = kind == "word";
                left = Fraction(sa, i % 31 == 0 ? 0 : word ? a : a % 1_048_577, word ? b | 1 : b % 64 + 1);
                right = Fraction(sb, i % 17 == 0 ? 0 : word ? c : c % 1_048_577, word ? d | 1 : d % 64 + 1);
            }
        }
        ulong fraction = (i / 2048 % 4) switch { 0 => 0, 1 => 1, 2 => 0xfffffffffffff, _ => a & 0xfffffffffffff };
        ulong bits = ((ulong)(i / 2048 % 2) << 63) | ((ulong)(i % 2048) << 52) | fraction;
        return new(left, right, bits, i);
    }

    private static WideInput Fraction(int sign, ulong n, ulong d) => new(sign, new(-1, n), new(-1, d));

    private static ulong Next(ref ulong state)
    {
        state ^= state >> 12;
        state ^= state << 25;
        state ^= state >> 27;
        return unchecked(state * 2685821657736338717UL);
    }
}
