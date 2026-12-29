using System;
using System.Numerics;

namespace KhaozEngine.Render3D.Internal;

/// <summary>A reduced fraction with inline storage for 63-bit numerator and denominator magnitudes.</summary>
internal readonly struct WaterOpticsExact : IEquatable<WaterOpticsExact>, IWaterOpticsErrorNumber<WaterOpticsExact>
{
    private sealed record Wide(BigInteger Numerator, BigInteger Denominator);

    private readonly long _numerator;
    private readonly long _denominator;
    private readonly Wide? _wide;
    private long SmallDenominator => _denominator == 0 ? 1 : _denominator;
    private BigInteger Numerator => _wide?.Numerator ?? _numerator;
    private BigInteger Denominator => _wide?.Denominator ?? SmallDenominator;

    private WaterOpticsExact(long numerator, long denominator)
    {
        _numerator = numerator;
        _denominator = denominator;
    }

    private WaterOpticsExact(Wide wide) => _wide = wide;

    internal WaterOpticsExact(BigInteger numerator, BigInteger denominator)
    {
        if (denominator.IsZero) throw new DivideByZeroException();
        if (numerator.IsZero) return;
        if (denominator.Sign < 0) (numerator, denominator) = (-numerator, -denominator);
        BigInteger divisor = BigInteger.GreatestCommonDivisor(BigInteger.Abs(numerator), denominator);
        numerator /= divisor;
        denominator /= divisor;
        if (numerator >= -long.MaxValue && numerator <= long.MaxValue && denominator <= long.MaxValue)
        {
            _numerator = (long)numerator;
            _denominator = (long)denominator;
        }
        else _wide = new(numerator, denominator);
    }

    internal int Sign => _wide?.Numerator.Sign ?? Math.Sign(_numerator);
    internal static WaterOpticsExact Abs(WaterOpticsExact value) => value.Sign < 0 ? -value : value;
    internal static WaterOpticsExact Max(WaterOpticsExact a, WaterOpticsExact b) => a.CompareTo(b) >= 0 ? a : b;
    internal static WaterOpticsExact Min(WaterOpticsExact a, WaterOpticsExact b) => a.CompareTo(b) <= 0 ? a : b;

    internal static WaterOpticsExact From(float value)
    {
        int bits = BitConverter.SingleToInt32Bits(value);
        int exponent = (bits >> 23) & 255;
        int significand = bits & 0x7fffff;
        if (exponent != 0) significand |= 1 << 23;
        if (significand == 0) return default;
        int zeros = BitOperations.TrailingZeroCount((uint)significand);
        significand >>= zeros;
        int shift = Math.Max(0, exponent - 1) - 149 + zeros;
        long signed = bits < 0 ? -significand : significand;
        if (shift is >= -62 and < 0) return new(signed, 1L << -shift);
        // Removing trailing zeros leaves at most 24 - zeros significand bits.
        if (shift >= 0 && shift <= 39 + zeros) return new(signed << shift, 1L);
        return shift < 0 ? new((BigInteger)signed, BigInteger.One << -shift)
            : new((BigInteger)signed << shift, BigInteger.One);
    }

    public static implicit operator WaterOpticsExact(int value) => new(value, 1L);

    public static WaterOpticsExact operator +(WaterOpticsExact a, WaterOpticsExact b)
    {
        if (a.Sign == 0) return b;
        if (b.Sign == 0) return a;
        if (a._wide is not null || b._wide is not null)
            return new(a.Numerator * b.Denominator + b.Numerator * a.Denominator, a.Denominator * b.Denominator);
        // Two products of signed 63-bit magnitudes sum to less than 2^127.
        if (a._denominator == b._denominator)
            return Reduce((Int128)a._numerator + b._numerator, a._denominator);
        return Reduce((Int128)a._numerator * b._denominator + (Int128)b._numerator * a._denominator,
            (Int128)a._denominator * b._denominator);
    }

    public static WaterOpticsExact operator -(WaterOpticsExact value) =>
        value._wide is Wide wide ? new(new Wide(-wide.Numerator, wide.Denominator))
        : new(-value._numerator, value.SmallDenominator);

    public static WaterOpticsExact operator -(WaterOpticsExact a, WaterOpticsExact b) => a + -b;

    public static WaterOpticsExact operator *(WaterOpticsExact a, WaterOpticsExact b)
    {
        if (a.Sign == 0 || b.Sign == 0) return default;
        if (a._wide is not null || b._wide is not null)
            return new(a.Numerator * b.Numerator, a.Denominator * b.Denominator);
        return Reduce((Int128)a._numerator * b._numerator, (Int128)a._denominator * b._denominator);
    }

    public static WaterOpticsExact operator /(WaterOpticsExact a, WaterOpticsExact b)
    {
        if (b.Sign == 0) throw new DivideByZeroException();
        if (a.Sign == 0) return default;
        if (a._wide is not null || b._wide is not null)
            return new(a.Numerator * b.Denominator, a.Denominator * b.Numerator);
        Int128 numerator = (Int128)a._numerator * b._denominator;
        Int128 denominator = (Int128)a._denominator * b._numerator;
        return denominator < 0 ? Reduce(-numerator, -denominator) : Reduce(numerator, denominator);
    }

    private static WaterOpticsExact Reduce(Int128 numerator, Int128 denominator)
    {
        if (numerator == 0) return default;
        UInt128 magnitude = (UInt128)Int128.Abs(numerator);
        UInt128 divisor = (UInt128)denominator;
        if (UInt128.IsPow2(divisor))
        {
            int shift = (int)UInt128.TrailingZeroCount(magnitude | divisor);
            numerator >>= shift;
            denominator >>= shift;
            if (numerator >= -long.MaxValue && numerator <= long.MaxValue && denominator <= long.MaxValue)
                return new((long)numerator, (long)denominator);
            return new(new Wide((BigInteger)numerator, (BigInteger)denominator));
        }
        if (magnitude <= ulong.MaxValue && divisor <= ulong.MaxValue)
        {
            ulong left = (ulong)magnitude, right = (ulong)divisor;
            while (right != 0) (left, right) = (right, left % right);
            numerator /= left;
            denominator /= left;
            if (numerator >= -long.MaxValue && numerator <= long.MaxValue && denominator <= long.MaxValue)
                return new((long)numerator, (long)denominator);
            return new(new Wide((BigInteger)numerator, (BigInteger)denominator));
        }
        return new((BigInteger)numerator, (BigInteger)denominator);
    }

    static WaterOpticsExact IWaterOpticsErrorNumber<WaterOpticsExact>.From(float value) => From(value);
    static WaterOpticsExact IWaterOpticsErrorNumber<WaterOpticsExact>.Abs(WaterOpticsExact value) => Abs(value);
    static WaterOpticsExact IWaterOpticsErrorNumber<WaterOpticsExact>.Max(WaterOpticsExact a, WaterOpticsExact b) => Max(a, b);
    static WaterOpticsExact IWaterOpticsErrorNumber<WaterOpticsExact>.Convert(WaterOpticsExact value) => value;

    internal WaterOpticsErrorInterval Enclose() => _wide is Wide wide
        ? WaterOpticsErrorInterval.FromRatio(wide.Numerator, wide.Denominator)
        : WaterOpticsErrorInterval.FromRatio(_numerator, SmallDenominator);

    float IWaterOpticsErrorNumber<WaterOpticsExact>.UpperSingle()
    {
        int lo = 0, hi = BitConverter.SingleToInt32Bits(.0001f) + 1;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (From(BitConverter.Int32BitsToSingle(mid)).CompareTo(this) < 0) lo = mid + 1;
            else hi = mid;
        }
        return BitConverter.Int32BitsToSingle(lo);
    }

    public int CompareTo(WaterOpticsExact other)
    {
        if (_wide is not null || other._wide is not null)
            return (Numerator * other.Denominator).CompareTo(other.Numerator * Denominator);
        if (_denominator == other._denominator) return _numerator.CompareTo(other._numerator);
        return ((Int128)_numerator * other.SmallDenominator).CompareTo((Int128)other._numerator * SmallDenominator);
    }

    public bool Equals(WaterOpticsExact other) =>
        _wide is null ? other._wide is null && _numerator == other._numerator && SmallDenominator == other.SmallDenominator
        : _wide == other._wide;

    public override bool Equals(object? obj) => obj is WaterOpticsExact other && Equals(other);

    public override int GetHashCode() => _wide?.GetHashCode() ?? HashCode.Combine(_numerator, SmallDenominator);
}
