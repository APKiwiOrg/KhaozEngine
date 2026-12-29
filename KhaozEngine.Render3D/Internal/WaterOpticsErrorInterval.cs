using System;
using System.Numerics;

namespace KhaozEngine.Render3D.Internal;

/// <summary>Outward binary64 enclosures for the exact sampler error calculation.</summary>
internal readonly struct WaterOpticsErrorInterval : IWaterOpticsErrorNumber<WaterOpticsErrorInterval>
{
    internal sealed class UndecidedException : Exception { }

    private readonly double _lower;
    private readonly double _upper;

    private WaterOpticsErrorInterval(double lower, double upper)
    {
        _lower = lower;
        _upper = upper;
    }

    private bool IsZero => _lower == 0 && _upper == 0;

    public static WaterOpticsErrorInterval From(float value)
    {
        uint magnitude = BitConverter.SingleToUInt32Bits(value) & 0x7fffffffu;
        if (magnitude is > 0 and < 0x00800000u) throw new UndecidedException();
        return new(value, value);
    }
    public static WaterOpticsErrorInterval Convert(WaterOpticsExact value) => value.Enclose();

    internal static WaterOpticsErrorInterval FromRatio(long numerator, long denominator) =>
        denominator == 1 ? EncloseInteger(numerator) : EncloseInteger(numerator) / EncloseInteger(denominator);

    internal static WaterOpticsErrorInterval FromRatio(BigInteger numerator, BigInteger denominator) =>
        EncloseInteger(numerator) / EncloseInteger(denominator);

    private static WaterOpticsErrorInterval EncloseInteger(long value)
    {
        const long exactLimit = 1L << 53;
        double rounded = value;
        return value is >= -exactLimit and <= exactLimit ? new(rounded, rounded) : Outward(rounded, rounded);
    }

    private static WaterOpticsErrorInterval EncloseInteger(BigInteger value)
    {
        BigInteger magnitude = BigInteger.Abs(value);
        long bits = magnitude.GetBitLength();
        if (bits <= 53) return EncloseInteger((long)value);
        if (bits > 1023) throw new UndecidedException();
        int shift = (int)bits - 53;
        double leading = (double)(long)(magnitude >> shift);
        // Both endpoints are exact binary64 values: a 53-bit prefix times a power of two.
        double lower = Math.ScaleB(leading, shift), upper = Math.ScaleB(leading + 1, shift);
        return value.Sign < 0 ? new(-upper, -lower) : new(lower, upper);
    }

    private static WaterOpticsErrorInterval Outward(double lower, double upper)
    {
        // A normal endpoint also bounds a subnormal result flushed to zero.
        const double minimumNormal = 2.2250738585072014E-308;
        if (!double.IsFinite(lower) || !double.IsFinite(upper)) throw new UndecidedException();
        return new(Math.Abs(lower) <= minimumNormal ? -minimumNormal : Math.BitDecrement(lower),
            Math.Abs(upper) <= minimumNormal ? minimumNormal : Math.BitIncrement(upper));
    }

    public static WaterOpticsErrorInterval operator +(WaterOpticsErrorInterval a, WaterOpticsErrorInterval b) =>
        a.IsZero ? b : b.IsZero ? a : Outward(a._lower + b._lower, a._upper + b._upper);

    public static WaterOpticsErrorInterval operator -(WaterOpticsErrorInterval a, WaterOpticsErrorInterval b) =>
        b.IsZero ? a : Outward(a._lower - b._upper, a._upper - b._lower);

    public static WaterOpticsErrorInterval operator *(WaterOpticsErrorInterval a, WaterOpticsErrorInterval b)
    {
        if (a.IsZero || b.IsZero) return default;
        if (a._lower >= 0 && b._lower >= 0) return Outward(a._lower * b._lower, a._upper * b._upper);
        double ll = a._lower * b._lower, lu = a._lower * b._upper;
        double ul = a._upper * b._lower, uu = a._upper * b._upper;
        return Outward(Math.Min(Math.Min(ll, lu), Math.Min(ul, uu)), Math.Max(Math.Max(ll, lu), Math.Max(ul, uu)));
    }

    public static WaterOpticsErrorInterval operator /(WaterOpticsErrorInterval a, WaterOpticsErrorInterval b)
    {
        if (b._lower <= 0 && b._upper >= 0) throw new UndecidedException();
        if (a.IsZero) return default;
        if (a._lower >= 0 && b._lower > 0) return Outward(a._lower / b._upper, a._upper / b._lower);
        return a * Outward(1 / b._upper, 1 / b._lower);
    }

    public static WaterOpticsErrorInterval Abs(WaterOpticsErrorInterval value)
    {
        if (value._lower >= 0) return value;
        if (value._upper <= 0) return new(-value._upper, -value._lower);
        return new(0, Math.Max(-value._lower, value._upper));
    }

    public static WaterOpticsErrorInterval Max(WaterOpticsErrorInterval a, WaterOpticsErrorInterval b) =>
        new(Math.Max(a._lower, b._lower), Math.Max(a._upper, b._upper));

    public int CompareTo(WaterOpticsErrorInterval other)
    {
        if (_upper < other._lower) return -1;
        if (_lower > other._upper) return 1;
        if (_lower == _upper && other._lower == other._upper && _lower == other._lower) return 0;
        throw new UndecidedException();
    }

    public float UpperSingle()
    {
        if (IsZero) return 0;
        if (_lower < 1.17549435E-38f) throw new UndecidedException();
        float low = CeilSingle(_lower), high = CeilSingle(_upper);
        if (BitConverter.SingleToInt32Bits(low) != BitConverter.SingleToInt32Bits(high))
            throw new UndecidedException();
        return high;
    }

    private static float CeilSingle(double value)
    {
        float rounded = (float)value;
        return rounded < value ? FloatUlp.Up(rounded) : rounded;
    }
}
