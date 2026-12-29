using System;
using System.Numerics;
using KhaozEngine.Primitives.Internal;

namespace KhaozEngine.Render3D.Internal;

internal readonly struct WaterOpticsExact : IEquatable<WaterOpticsExact>, IWaterOpticsErrorNumber<WaterOpticsExact>
{
    private readonly ExactFraction _fraction;

    private WaterOpticsExact(ExactFraction fraction) => _fraction = fraction;
    internal WaterOpticsExact(BigInteger numerator, BigInteger denominator) : this(new ExactFraction(numerator, denominator)) { }

    internal int Sign => _fraction.Sign;
    internal static WaterOpticsExact Abs(WaterOpticsExact value) => value.Sign < 0 ? -value : value;
    internal static WaterOpticsExact Max(WaterOpticsExact a, WaterOpticsExact b) => a.CompareTo(b) >= 0 ? a : b;
    internal static WaterOpticsExact Min(WaterOpticsExact a, WaterOpticsExact b) => a.CompareTo(b) <= 0 ? a : b;
    internal static WaterOpticsExact From(float value) => new(ExactFraction.From(value));

    public static implicit operator WaterOpticsExact(int value) => new((ExactFraction)value);
    public static WaterOpticsExact operator +(WaterOpticsExact a, WaterOpticsExact b) => new(a._fraction + b._fraction);
    public static WaterOpticsExact operator -(WaterOpticsExact value) => new(-value._fraction);
    public static WaterOpticsExact operator -(WaterOpticsExact a, WaterOpticsExact b) => new(a._fraction - b._fraction);
    public static WaterOpticsExact operator *(WaterOpticsExact a, WaterOpticsExact b) => new(a._fraction * b._fraction);
    public static WaterOpticsExact operator /(WaterOpticsExact a, WaterOpticsExact b) => new(a._fraction / b._fraction);

    static WaterOpticsExact IWaterOpticsErrorNumber<WaterOpticsExact>.From(float value) => From(value);
    static WaterOpticsExact IWaterOpticsErrorNumber<WaterOpticsExact>.Abs(WaterOpticsExact value) => Abs(value);
    static WaterOpticsExact IWaterOpticsErrorNumber<WaterOpticsExact>.Max(WaterOpticsExact a, WaterOpticsExact b) => Max(a, b);
    static WaterOpticsExact IWaterOpticsErrorNumber<WaterOpticsExact>.Convert(WaterOpticsExact value) => value;

    internal WaterOpticsErrorInterval Enclose() => _fraction.TryGetInline(out long numerator, out long denominator)
        ? WaterOpticsErrorInterval.FromRatio(numerator, denominator)
        : WaterOpticsErrorInterval.FromRatio(_fraction.Numerator, _fraction.Denominator);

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

    public int CompareTo(WaterOpticsExact other) => _fraction.CompareTo(other._fraction);
    public bool Equals(WaterOpticsExact other) => _fraction.Equals(other._fraction);
    public override bool Equals(object? obj) => obj is WaterOpticsExact other && Equals(other);
    public override int GetHashCode() => _fraction.TryGetInline(out long numerator, out long denominator)
        ? HashCode.Combine(numerator, denominator)
        : _fraction.GetHashCode();
}
