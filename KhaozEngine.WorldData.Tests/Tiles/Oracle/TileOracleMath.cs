using System;
using KhaozEngine.Native;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

internal static class TileOracleMath
{
    // These input and output bits were captured from the native math at SourceInventory.Control.
    internal static float Sin(float value)
    {
        uint input = BitConverter.SingleToUInt32Bits(value);
        uint expected = input switch
        {
            0x3eee747c => 0x3ee5ed78,
            0x3f6e747c => 0x3f4d704d,
            0x3fc90fdb => 0x3f800000,
            0x80000000 => 0x80000000,
            0xbf6e747c => 0xbf4d704d,
            0xbfc90fdb => 0xbf800000,
            0xbfee747c => 0xbf752758,
            0xc0490fdb => 0x33bbbd2e,
            _ => throw new InvalidOperationException(),
        };
        return Verify(true, input, expected, PortableMath.Sin(value));
    }

    internal static float Cos(float value)
    {
        uint input = BitConverter.SingleToUInt32Bits(value);
        uint expected = input switch
        {
            0x3eee747c => 0x3f64bbf3,
            0x3f1c63c7 => 0x3f51b2bc,
            0x3f1c63c8 => 0x3f51b2bc,
            0x3f1c764b => 0x3f51a81d,
            0x3f1c764c => 0x3f51a81c,
            0x3f32b8c2 => 0x3f441b7d,
            0x3f6e747c => 0x3f18bea6,
            0x3f75be0b => 0x3f12d5e8,
            0x3fc90fdb => 0xb33bbd2e,
            0x80000000 => 0x3f800000,
            0xbf6e747c => 0x3f18bea6,
            0xbfc90fdb => 0xb33bbd2e,
            0xbfee747c => 0xbe937436,
            0xc0490fdb => 0xbf800000,
            _ => throw new InvalidOperationException(),
        };
        return Verify(false, input, expected, PortableMath.Cos(value));
    }

    private static float Verify(bool sine, uint input, uint expected, float value)
    {
        uint observed = BitConverter.SingleToUInt32Bits(value);
        if (observed != expected)
            throw new TileOracleMathDrift(sine, input, expected, observed);
        return value;
    }
}

internal sealed class TileOracleMathDrift(bool sine, uint input, uint expected, uint observed) : InvalidOperationException
{
    internal bool Sine { get; } = sine;
    internal uint InputBits { get; } = input;
    internal uint ExpectedBits { get; } = expected;
    internal uint ObservedBits { get; } = observed;

    public override string Message =>
        $"O {(Sine ? "sine" : "cosine")} input {InputBits:x8} expected {ExpectedBits:x8}, observed {ObservedBits:x8}.";
}
