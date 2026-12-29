using System;
using System.Numerics;

using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Render3D.WaterOpticsBigIntegerReference;
internal readonly struct ReferenceFraction : IEquatable<ReferenceFraction>, IComparable<ReferenceFraction>
{
    private readonly BigInteger _numerator;
    private readonly BigInteger _denominator;
    internal BigInteger Denominator => _denominator.IsZero ? BigInteger.One : _denominator;

    internal ReferenceFraction(BigInteger numerator, BigInteger denominator)
    {
        if (denominator.IsZero) throw new DivideByZeroException();
        if (denominator.Sign < 0) (numerator, denominator) = (-numerator, -denominator);
        BigInteger divisor = BigInteger.GreatestCommonDivisor(BigInteger.Abs(numerator), denominator);
        _numerator = numerator / divisor;
        _denominator = denominator / divisor;
    }

    internal BigInteger Numerator => _numerator;

    internal int Sign => _numerator.Sign;
    internal static ReferenceFraction Abs(ReferenceFraction value) => value.Sign < 0 ? -value : value;
    internal static ReferenceFraction Max(ReferenceFraction a, ReferenceFraction b) => a.CompareTo(b) >= 0 ? a : b;
    internal static ReferenceFraction Min(ReferenceFraction a, ReferenceFraction b) => a.CompareTo(b) <= 0 ? a : b;

    internal static BigInteger FloatInteger(float value)
    {
        int bits = BitConverter.SingleToInt32Bits(value);
        int exponent = (bits >> 23) & 255;
        int significand = bits & 0x7fffff;
        if (exponent != 0) significand |= 1 << 23;
        BigInteger integer = (BigInteger)significand << Math.Max(0, exponent - 1);
        return bits < 0 ? -integer : integer;
    }

    internal static ReferenceFraction From(float value) => new(FloatInteger(value), BigInteger.One << 149);
    public static implicit operator ReferenceFraction(int value) => new(value, BigInteger.One);
    public static ReferenceFraction operator +(ReferenceFraction a, ReferenceFraction b) =>
        new(a._numerator * b.Denominator + b._numerator * a.Denominator, a.Denominator * b.Denominator);
    public static ReferenceFraction operator -(ReferenceFraction a) => new(-a._numerator, a.Denominator);
    public static ReferenceFraction operator -(ReferenceFraction a, ReferenceFraction b) => a + -b;
    public static ReferenceFraction operator *(ReferenceFraction a, ReferenceFraction b) =>
        new(a._numerator * b._numerator, a.Denominator * b.Denominator);
    public static ReferenceFraction operator /(ReferenceFraction a, ReferenceFraction b) =>
        new(a._numerator * b.Denominator, a.Denominator * b._numerator);

    public int CompareTo(ReferenceFraction other) => (_numerator * other.Denominator).CompareTo(other._numerator * Denominator);
    public bool Equals(ReferenceFraction other) => _numerator == other._numerator && Denominator == other.Denominator;
    public override bool Equals(object? obj) => obj is ReferenceFraction other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(_numerator, Denominator);
}

internal readonly record struct ReferencePoint(ReferenceFraction X, ReferenceFraction Z)
{
    internal static ReferencePoint From(Vector3 vertex) => new(ReferenceFraction.From(vertex.X), ReferenceFraction.From(vertex.Z));
    internal static ReferenceFraction Cross(ReferencePoint a, ReferencePoint b, ReferencePoint c) =>
        (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);
}
internal sealed class ReferenceTriangle
{
    internal readonly WaterOpticsTriangle Source;
    internal readonly ReferencePoint A, B, C;
    internal readonly ReferenceFraction Determinant, SlopeX, SlopeZ, Intercept;

    internal ReferenceTriangle(WaterOpticsTriangle triangle)
    {
        Source = triangle;
        A = ReferencePoint.From(triangle.A);
        B = ReferencePoint.From(triangle.B);
        C = ReferencePoint.From(triangle.C);
        Determinant = ReferencePoint.Cross(A, B, C);
        if (Determinant.Sign == 0) throw new ArgumentException("Projected triangles must have nonzero area.", nameof(triangle));
        ReferenceFraction qa = ReferenceFraction.From(triangle.A.Y);
        ReferenceFraction db = ReferenceFraction.From(triangle.B.Y) - qa;
        ReferenceFraction dc = ReferenceFraction.From(triangle.C.Y) - qa;
        SlopeX = (db * (C.Z - A.Z) - dc * (B.Z - A.Z)) / Determinant;
        SlopeZ = ((B.X - A.X) * dc - (C.X - A.X) * db) / Determinant;
        Intercept = qa - SlopeX * A.X - SlopeZ * A.Z;
    }

    internal ReferenceFraction Height(ReferencePoint p) => SlopeX * p.X + SlopeZ * p.Z + Intercept;
    internal bool SamePlane(ReferenceTriangle other) =>
        SlopeX.Equals(other.SlopeX) && SlopeZ.Equals(other.SlopeZ) && Intercept.Equals(other.Intercept);
}
