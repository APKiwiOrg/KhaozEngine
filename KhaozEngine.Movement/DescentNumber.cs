using System;
using System.Numerics;
using KhaozEngine.Primitives.Internal;

namespace KhaozEngine.Movement;

/// <summary>Exact rational predicates over captured binary coordinates.</summary>
internal readonly struct DescentNumber : IComparable<DescentNumber>, IEquatable<DescentNumber>
{
    readonly ExactFraction _value;

    DescentNumber(ExactFraction value) => _value = value;
    internal DescentNumber(BigInteger numerator, BigInteger denominator) : this(new ExactFraction(numerator, denominator)) { }
    internal DescentNumber(double value) : this(ExactFraction.From(value)) { }

    internal int Sign => _value.Sign;
    internal double Value => _value.Value;
    public int CompareTo(DescentNumber other) => _value.CompareTo(other._value);
    public bool Equals(DescentNumber other) => _value.Equals(other._value);
    public override bool Equals(object? obj) => obj is DescentNumber other && Equals(other);
    public override int GetHashCode() => _value.GetHashCode();
    public static DescentNumber operator +(DescentNumber a, DescentNumber b) => new(a._value + b._value);
    public static DescentNumber operator -(DescentNumber a, DescentNumber b) => new(a._value - b._value);
    public static DescentNumber operator *(DescentNumber a, DescentNumber b) => new(a._value * b._value);
    public static DescentNumber operator /(DescentNumber a, DescentNumber b) => new(a._value / b._value);
    public static bool operator <(DescentNumber a, DescentNumber b) => a.CompareTo(b) < 0;
    public static bool operator >(DescentNumber a, DescentNumber b) => a.CompareTo(b) > 0;
    public static bool operator <=(DescentNumber a, DescentNumber b) => a.CompareTo(b) <= 0;
    public static bool operator >=(DescentNumber a, DescentNumber b) => a.CompareTo(b) >= 0;
}
