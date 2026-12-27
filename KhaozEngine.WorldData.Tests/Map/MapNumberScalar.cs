using System;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapNumbers;

internal static class MapNumberScalar
{
    internal static void Evaluate(string op, MapNumberInputs input, Span<long> output)
    {
        try { Calculate(op, input, output); }
        catch (MapExactOverflowException) { output[0] = 1; }
        catch (ArgumentException) { output[0] = op == "single" ? 3 : 2; }
    }

    private static void Calculate(string op, MapNumberInputs input, Span<long> output)
    {
        var a = input.First;
        var b = input.Second;
        MapExactValue value;
        switch (op)
        {
            case "make": Write(new(input.A, input.RawDenominator), output); break;
            case "add": Write(a.Add(b), output); break;
            case "subtract": Write(a.Subtract(b), output); break;
            case "multiply": Write(a.Multiply(b), output); break;
            case "divide": Write(a.Divide(b), output); break;
            case "negate": Write(a.Negate(), output); break;
            case "compare": output[2] = a.CompareTo(b); break;
            case "floor": output[2] = a.Floor(); break;
            case "ceiling": output[2] = a.Ceiling(); break;
            case "to-single": output[2] = BitConverter.SingleToUInt32Bits(a.ToSingle()); break;
            case "to-double": output[2] = BitConverter.DoubleToInt64Bits(a.ToDouble()); break;
            case "single": Write(MapExactValue.FromSingle(BitConverter.UInt32BitsToSingle(input.Bits)), output); break;
            case "coord-single":
                if (MapMembershipCoordinates.Single(BitConverter.UInt32BitsToSingle(input.Bits), out value)) Write(value, output);
                else output[0] = (input.Bits & 0x7f800000) == 0x7f800000 ? 3 : 1;
                break;
            case "coord-rational":
                Int128 n = (Int128)input.A * input.B;
                Int128 d = (Int128)input.RawDenominator * input.Db;
                if (MapMembershipCoordinates.Rational(n, d, out value)) Write(value, output);
                else output[0] = d <= 0 ? 4 : 1;
                break;
            case "coord-add":
            case "coord-subtract":
                if (MapMembershipCoordinates.Add(a, b, out value, op == "coord-subtract")) Write(value, output);
                else output[0] = 1;
                break;
            case "coord-divide":
                if (MapMembershipCoordinates.Divide(a, input.Divisor, out value)) Write(value, output);
                else output[0] = input.Divisor <= 0 ? 4 : 1;
                break;
            case "world": World(input, output); break;
            case "point":
                MapExactPoint point = new(a, b, input.Third);
                MapExactPoint other = (input.Step % 4) switch
                {
                    1 => point with { X = Different(point.X) },
                    2 => point with { Y = Different(point.Y) },
                    3 => point with { Z = Different(point.Z) },
                    _ => point,
                };
                output[2] = point == other ? 1 : 0;
                break;
            case "xz-order": output[2] = new MapExactXz(a, b).CompareTo(new(input.Third, input.Step % 2 == 0 ? b : a)); break;
            case "portable": Portable(input, output); break;
            default: throw new InvalidOperationException(op);
        }
    }

    private static MapExactValue Different(MapExactValue value) => value.Sign == 0 ? new(1, 1) : default;

    private static void World(MapNumberInputs input, Span<long> output)
    {
        int d = input.Divisor;
        var address = d is >= 1 and <= 64 ? MapLatticeAddress.Create(input.A, input.B, d) : default;
        bool reverse = input.Step % 2 == 0;
        var frame = new MapLatticeFrame(new(13, 17), new(1, 100),
            reverse ? MapRowDirection.NegativeZ : MapRowDirection.PositiveZ, MapHeightDatum.WorldY0);
        if (MapMembershipCoordinates.World(frame, address, out var point))
        {
            Write(point.X, output);
            Write(point.Z, output[2..]);
        }
        else output[0] = d is < 1 or > 64 ? 4 : 1;
    }

    private static void Portable(MapNumberInputs input, Span<long> output)
    {
        ulong a = unchecked((ulong)input.A), b = unchecked((ulong)input.B);
        UInt128 product = (UInt128)a * b;
        UInt128 dividend = ((UInt128)(ulong)input.C << 64) | a;
        UInt128 divisor = input.Step % 2 == 0 ? b | 1UL : ((UInt128)(ulong)input.Da << 64) | b;
        var (q, r) = UInt128.DivRem(dividend, divisor);
        var gcd = product;
        var next = divisor;
        while (next != 0) (gcd, next) = (next, gcd % next);
        Write128(product, output[2..]);
        Write128(q, output[4..]);
        Write128(r, output[6..]);
        Write128(gcd, output[8..]);
        int shift = input.Step % 129;
        Write128(shift == 128 ? 0 : dividend << shift, output[10..]);
        Write128(shift == 128 ? 0 : dividend >> shift, output[12..]);
    }

    private static void Write128(UInt128 value, Span<long> output)
    {
        output[0] = unchecked((long)value);
        output[1] = unchecked((long)(value >> 64));
    }

    internal static void Write(MapExactValue value, Span<long> output)
    {
        output[2] = value.Numerator;
        output[3] = value.Denominator;
    }
}
