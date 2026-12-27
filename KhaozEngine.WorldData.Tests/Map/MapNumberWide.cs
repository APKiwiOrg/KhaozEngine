using System;
using System.Runtime.InteropServices;
using KhaozEngine.MapDoc.Spaces;

namespace KhaozEngine.Tests.WorldData.MapNumbers;

internal static class MapNumberWide
{
    internal static void Evaluate(string op, MapNumberInputs input, Span<long> output)
    {
        Span<uint> aWords = stackalloc uint[MapMembershipInteger.Words];
        Span<uint> bWords = stackalloc uint[MapMembershipInteger.Words];
        Span<uint> resultWords = stackalloc uint[MapMembershipInteger.Words];
        var a = new MapMembershipInteger(aWords);
        var b = new MapMembershipInteger(bWords);
        var result = new MapMembershipInteger(resultWords);
        a.Set(input.A);
        b.Set(input.B);
        int shift = (input.Step % 11) switch
        {
            0 => 0, 1 => 1, 2 => 31, 3 => 32, 4 => 63, 5 => 64, 6 => 65, 7 => 989,
            8 => 1013, 9 => 1901, _ => 1950,
        };
        MapMembershipInteger.ShiftLeft(a, shift, result);
        result.CopyTo(a);
        MapMembershipInteger.ShiftLeft(b, input.Step % 71, result);
        result.CopyTo(b);
        result.Clear();
        switch (op)
        {
            case "wide-add": MapMembershipInteger.Add(a, b, result); break;
            case "wide-multiply": MapMembershipInteger.Multiply(a, b, result); break;
            case "wide-inspect":
                output[2] = a.BitLength;
                output[3] = a.TrailingZeros;
                output[4] = a.TryInt64(out long small) ? 1 : 0;
                output[5] = small;
                output[6] = BitConverter.DoubleToInt64Bits(a.ToDouble());
                output[7] = MapMembershipInteger.CompareMagnitude(a, b);
                a.ShiftRight(input.Step % 129);
                a.CopyTo(result);
                break;
            case "wide-capacity":
                int bit = MapMembershipInteger.PredicateBits - 1;
                Span<byte> magnitude = stackalloc byte[bit / 8 + 1];
                magnitude.Clear();
                magnitude[^1] = (byte)(1 << (bit % 8));
                result.Load(magnitude, 1);
                break;
            default: throw new InvalidOperationException(op);
        }
        output[8] = result.Sign;
        var limbs = MemoryMarshal.Cast<long, uint>(output[9..]);
        resultWords.Slice(2, result.Length).CopyTo(limbs);
    }
}
