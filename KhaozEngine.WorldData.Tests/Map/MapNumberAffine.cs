using System;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapNumbers;

internal static class MapNumberAffine
{
    internal static void Evaluate(string op, MapNumberInputs input, MapMembershipExact exact, Span<long> output)
    {
        var a = input.First;
        var b = input.Second;
        var c = input.Third;
        MapExactXz start = new(a, b), end = new(a, b == new MapExactValue(1, 1) ? default : new(1, 1));
        var near = a.Numerator == long.MaxValue ? new(a.Numerator - 1, a.Denominator) : new MapExactValue(a.Numerator + 1, a.Denominator);
        MapExactXz point = new(input.Step % 3 == 0 ? a : input.Step % 3 == 1 ? near : c, c);
        if (op == "orientation")
        {
            if (input.Step % 4 == 3)
            {
                end = new(b, c);
                point = new(c, a);
            }
            output[1] = OrientationUsesExact(start, end, point) ? 1 : 0;
            output[2] = MapMembershipExact.Orientation(start, end, point);
            return;
        }

        try
        {
            if (op == "edge")
            {
                Write(MapMembershipAffine.Edge(start, new(b, c)), output);
                return;
            }
            if (op == "plane")
            {
                Write(MapMembershipAffine.Plane(Triangle(input)), output);
                return;
            }
            MapMembershipAffine affine = op == "sign" && input.Step % 4 != 3
                ? MapMembershipAffine.Edge(start, end)
                : Coefficients(input);
            if (op == "sign")
            {
                output[1] = affine.Filter(point).HasValue ? 0 : 1;
                output[2] = exact.Sign(affine, point);
            }
            else if (op == "try-value")
            {
                if (exact.TryValue(affine, point, out var value)) MapNumberScalar.Write(value, output);
                else output[0] = 1;
            }
            else if (op == "value-double") output[2] = BitConverter.DoubleToInt64Bits(exact.ValueDouble(affine, point));
            else throw new InvalidOperationException(op);
        }
        catch (MapExactOverflowException) { output[0] = 1; }
        catch (MapDocumentException e) when (e.Reason == MapDocumentRefusal.GeometryNotRepresentable) { output[0] = 2; }
    }

    private static MapExactTriangle Triangle(MapNumberInputs input)
    {
        MapExactValue one = new(1, 1), two = new(2, 1);
        MapExactPoint a = new(default, input.First, default);
        MapExactPoint b = new(one, input.Second, default);
        MapExactPoint c = new(default, input.Third, two);
        return (input.Step % 8) switch
        {
            1 => new(a, c, b),
            2 => new(default, new(one, one, default), new(two, default, default)),
            3 => new(default, new(one, one, one), new(two, two, two)),
            _ => new(a, b, c),
        };
    }

    private static MapMembershipAffine Coefficients(MapNumberInputs input)
    {
        int shift = input.Step % 141;
        var scale = BigInteger.One << shift;
        return input.Step % 8 == 0
            ? new(0, 0, input.C, input.Dc)
            : new(input.A * scale, input.B * (scale + 1), input.C, input.Dc * scale);
    }

    private static bool OrientationUsesExact(MapExactXz a, MapExactXz b, MapExactXz c)
    {
        var ax = MapMembershipInterval.Point(a.X).Negate();
        var az = MapMembershipInterval.Point(a.Z).Negate();
        var interval = MapMembershipInterval.Point(b.X).Add(ax).Multiply(MapMembershipInterval.Point(c.Z).Add(az))
            .Add(MapMembershipInterval.Point(b.Z).Add(az).Multiply(MapMembershipInterval.Point(c.X).Add(ax)).Negate());
        return interval.Low <= 0 && interval.High >= 0;
    }

    private static void Write(MapMembershipAffine affine, Span<long> output)
    {
        output[2] = affine.Direction;
        Write(affine.X, output[3..34]);
        Write(affine.Z, output[34..65]);
        Write(affine.C, output[65..96]);
        Write(affine.D, output[96..127]);
        output[127] = affine.Store.Compare(affine.X, affine.Z);

        void Write(MapMembershipCoefficient token, Span<long> target)
        {
            target[0] = token.Sign;
            if (token.Kind == 0)
            {
                target[1] = unchecked((long)(ulong)BigInteger.Abs(token.Inline));
                return;
            }
            var bytes = affine.Store.Magnitude(token);
            for (int i = 0; i < bytes.Length; i++)
                target[1 + i / 8] |= (long)bytes[i] << ((i % 8) * 8);
        }
    }
}
