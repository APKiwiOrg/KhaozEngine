using System;
using KhaozEngine.Native;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Tests.WorldData;

public sealed class PortableMathTests
{
    [NativeFact]
    public void PortableMathMatchesNativeExports()
    {
        // Native conformance inputs that expose last-bit drift in platform libm.
        float single = BitConverter.UInt32BitsToSingle(0x3E23_29F4);
        const float singleExponent = 1.75f;
        double number = BitConverter.UInt64BitsToDouble(0x3FC0_1029_47E7_003B);
        const double exponent = 1.7500000000000002;

        AssertBits(khaoz_worldmath_expf(single), PortableMath.Exp(single));
        AssertBits(khaoz_worldmath_sinf(single), PortableMath.Sin(single));
        AssertBits(khaoz_worldmath_cosf(single), PortableMath.Cos(single));
        AssertBits(khaoz_worldmath_acosf(single), PortableMath.Acos(single));
        AssertBits(khaoz_worldmath_powf(single, singleExponent), PortableMath.Pow(single, singleExponent));
        AssertBits(khaoz_worldmath_log2f(single), PortableMath.Log2(single));

        AssertBits(khaoz_worldmath_exp(number), PortableMath.Exp(number));
        AssertBits(khaoz_worldmath_sin(number), PortableMath.Sin(number));
        AssertBits(khaoz_worldmath_cos(number), PortableMath.Cos(number));
        AssertBits(khaoz_worldmath_acos(number), PortableMath.Acos(number));
        AssertBits(khaoz_worldmath_pow(number, exponent), PortableMath.Pow(number, exponent));
        AssertBits(khaoz_worldmath_log2(number), PortableMath.Log2(number));
    }

    private static void AssertBits(float expected, float actual) =>
        Assert.Equal(BitConverter.SingleToUInt32Bits(expected), BitConverter.SingleToUInt32Bits(actual));

    private static void AssertBits(double expected, double actual) =>
        Assert.Equal(BitConverter.DoubleToUInt64Bits(expected), BitConverter.DoubleToUInt64Bits(actual));
}
