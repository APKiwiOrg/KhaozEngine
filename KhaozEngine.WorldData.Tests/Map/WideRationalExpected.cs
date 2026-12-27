using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapNumbers;

internal readonly record struct WideExpected(int Status, long Scalar, MapWideRational Value, MapWideRational Second = default)
{
    internal WideExpected(MapWideRational value) : this(0, 0, value) { }
    internal WideExpected(long scalar) : this(0, scalar, default) { }

    internal static WideExpected Evaluate(string op, WideRationalInputs input, MapWideRational a, MapWideRational b)
    {
        try
        {
            return op switch
            {
                "make" => new(a),
                "add" => new(a.Add(b)),
                "subtract" => new(a.Subtract(b)),
                "multiply" => new(a.Multiply(b)),
                "divide" => new(a.Divide(b)),
                "negate" => new(a.Negate()),
                "abs" => new(a.Abs()),
                "compare" => new((long)a.CompareTo(b)),
                "equals" => new(a.Equals(b) ? 1L : 0L),
                "min" => new(MapWideRational.Min(a, b)),
                "max" => new(MapWideRational.Max(a, b)),
                "sign" => new((long)a.Sign),
                "narrow" => a.TryNarrow(out MapExactValue narrowed) ? new(MapWideRational.From(narrowed)) : new(1, 0, default),
                "to-double" => new(DoubleBits(a)),
                "from-bounded" => new(MapWideRational.From(Bounded(input))),
                "from-long" => new(MapWideRational.From(unchecked((long)input.A.Numerator.Low))),
                "from-double" => new(MapWideRational.FromDouble(BitConverter.UInt64BitsToDouble(input.Binary64))),
                "double-roundtrip" => new(DoubleBits(MapWideRational.FromDouble(BitConverter.UInt64BitsToDouble(input.Binary64)))),
                "xz-order" => new((long)new MapWideXz(a, b).CompareTo(new(b, input.Index % 2 == 0 ? b : a))),
                "xz-narrow" => XzNarrow(a, b),
                "point" => Point(input),
                _ => throw new InvalidOperationException(op),
            };
        }
        catch (DivideByZeroException) when (op == "divide") { return new(2, 0, default); }
        catch (ArgumentException) when (op is "from-double" or "double-roundtrip") { return new(3, 0, default); }
    }

    private static long DoubleBits(MapWideRational value)
    {
        var result = value.ToDouble();
        long bits = BitConverter.DoubleToInt64Bits(result);
        if (!double.IsNaN(result)) return bits;
        long expected = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? 0x7ff8000000000000L : unchecked((long)0xfff8000000000000UL);
        Assert.Equal(expected, bits);
        return 0x7ff8000000000000L;
    }

    private static MapExactValue Bounded(WideRationalInputs input) =>
        new(unchecked((long)input.A.Numerator.Low), (long)(input.B.Denominator.Low % 63) + 1);

    private static WideExpected XzNarrow(MapWideRational a, MapWideRational b)
    {
        if (!new MapWideXz(a, b).TryNarrow(out var point)) return new(1, 0, default);
        return new(0, 0, MapWideRational.From(point.X), MapWideRational.From(point.Z));
    }

    private static WideExpected Point(WideRationalInputs input)
    {
        var v = Bounded(input);
        var y = new MapExactValue(input.Index + 1, 3);
        var wide = MapWidePoint.From(new(v, y, default));
        var other = wide with { Y = input.Index % 2 == 0 ? wide.Y : default };
        Assert.Equal(MapWideRational.From(v), wide.X);
        Assert.Equal(default, wide.Z);
        Assert.Equal(wide.X, wide.Xz.X);
        Assert.Equal(wide.Z, wide.Xz.Z);
        return new(0, wide == other ? 1 : 0, wide.Y);
    }

    internal void Write(BinaryWriter sink)
    {
        sink.Write(Status);
        sink.Write(Scalar);
        sink.Write(Value.Sign);
        WriteMagnitude(sink, Value.Numerator);
        WriteMagnitude(sink, Value.Denominator);
        sink.Write(Second.Sign);
        WriteMagnitude(sink, Second.Numerator);
        WriteMagnitude(sink, Second.Denominator);
    }

    internal static string Describe(MapWideRational value) =>
        (value.Sign < 0 ? "-" : "") + Hex(value.Numerator) + "/" + Hex(value.Denominator);

    public override string ToString() => FormattableString.Invariant($"{Status} {Scalar} {Describe(Value)} {Describe(Second)}");

    private static string Hex(BigInteger value) =>
        Convert.ToHexStringLower(BigInteger.Abs(value).ToByteArray(isUnsigned: true, isBigEndian: true));

    private static void WriteMagnitude(BinaryWriter sink, BigInteger value)
    {
        if (value.IsZero)
        {
            sink.Write(0);
            return;
        }
        var bytes = BigInteger.Abs(value).ToByteArray(isUnsigned: true);
        sink.Write(bytes.Length);
        sink.Write(bytes);
    }
}
