using System;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Trace;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Tests.WorldData;

public sealed class MathTraceTests
{
    private const int GridFractionBits = 16;
    private const int GridSize = 1 << GridFractionBits;
    private const int HalfGrid = GridSize / 2;
    private const int PowGridSide = 256;
    private const uint SingleOneBits = 0x3F80_0000;
    private const ulong DoubleOneBits = 0x3FF0_0000_0000_0000;
    private const uint SingleSignBit = 0x8000_0000;
    private const ulong DoubleSignBit = 0x8000_0000_0000_0000;

    [NativeFact]
    public void MathTraceMatchesGolden()
    {
        var trace = new WorldTraceWriter();
        TraceSingle("expf", SingleExpInput, khaoz_worldmath_expf);
        TraceSingle("sinf", SingleTrigInput, khaoz_worldmath_sinf);
        TraceSingle("cosf", SingleTrigInput, khaoz_worldmath_cosf);
        TraceSingle("acosf", SingleAcosInput, khaoz_worldmath_acosf);
        trace.Step("powf");
        for (int i = 0; i < GridSize; i++)
            trace.Add(khaoz_worldmath_powf(SingleDyadic(PowBaseNumerator(i), 7), SingleDyadic(PowExponentNumerator(i), 3)));
        TraceSingle("log2f", SingleLog2Input, khaoz_worldmath_log2f);

        TraceDouble("exp", DoubleExpInput, khaoz_worldmath_exp);
        TraceDouble("sin", DoubleTrigInput, khaoz_worldmath_sin);
        TraceDouble("cos", DoubleTrigInput, khaoz_worldmath_cos);
        TraceDouble("acos", DoubleAcosInput, khaoz_worldmath_acos);
        trace.Step("pow");
        for (int i = 0; i < GridSize; i++)
            trace.Add(khaoz_worldmath_pow(DoubleDyadic(PowBaseNumerator(i), 7), DoubleDyadic(PowExponentNumerator(i), 3)));
        TraceDouble("log2", DoubleLog2Input, khaoz_worldmath_log2);

        trace.Step("specials");
        TraceSpecials(trace);

        AssertMatchesGolden(WorldTraceDigest.Compute(trace));

        void TraceSingle(string name, Func<int, float> input, Func<float, float> evaluate)
        {
            trace.Step(name);
            for (int i = 0; i < GridSize; i++)
                trace.Add(evaluate(input(i)));
        }

        void TraceDouble(string name, Func<int, double> input, Func<double, double> evaluate)
        {
            trace.Step(name);
            for (int i = 0; i < GridSize; i++)
                trace.Add(evaluate(input(i)));
        }
    }

    private static void AssertMatchesGolden(WorldTraceDigest digest)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Goldens", "math.trace.sha256");
        string[] actual = [$"trace {digest.Sha256}", .. digest.Steps.Select(step => $"{step.Name} {step.Sha256}")];
        if (!File.Exists(path))
            Assert.Fail($"Missing WorldTrace golden at {path}.{Environment.NewLine}{string.Join(Environment.NewLine, actual)}");

        string[] expected = File.ReadAllLines(path);
        for (int row = 1; row < Math.Max(expected.Length, actual.Length); row++)
        {
            string expectedStep = row < expected.Length ? expected[row] : "(missing)";
            string actualStep = row < actual.Length ? actual[row] : "(missing)";
            Assert.True(expectedStep == actualStep,
                $"First differing WorldTrace step at row {row}: expected {expectedStep}, got {actualStep}.");
        }

        Assert.Equal(expected.FirstOrDefault(), actual[0]);
    }

    // The dyadic exp grids cross the underflow, subnormal, normal and overflow output ranges.
    private static float SingleExpInput(int index) => SingleDyadic(index * 194 - 104 * GridSize, GridFractionBits);
    private static double DoubleExpInput(int index) => DoubleDyadic(index * 1464 - 752 * GridSize, GridFractionBits);

    // Trig uses both signs of the same finite bit patterns, including the subnormal exponent.
    private static float SingleTrigInput(int index) => SingleWithSign(SingleMagnitudeBits((uint)(index / 2 + 1)), index % 2 != 0);
    private static double DoubleTrigInput(int index) => DoubleWithSign(DoubleMagnitudeBits((ulong)(index / 2 + 1)), index % 2 != 0);

    // Cycle through exponent fields and vary the significand with an odd integer stride.
    private static uint SingleMagnitudeBits(uint index)
    {
        uint exponent = index % 255 << 23;
        uint significand = unchecked(index * 0x9E37_79B9) & 0x007F_FFFF;
        return exponent | significand;
    }

    private static ulong DoubleMagnitudeBits(ulong index)
    {
        ulong exponent = index % 2047 << 52;
        ulong significand = unchecked(index * 0x9E37_79B9_7F4A_7C15) & 0x000F_FFFF_FFFF_FFFF;
        return exponent | significand;
    }

    // Acos spends half the grid evenly across [-1, 1) and half at and just inside either endpoint.
    private static float SingleAcosInput(int index) => index < HalfGrid
        ? SingleDyadic(index - HalfGrid / 2, GridFractionBits - 2)
        : SingleWithSign(SingleOneBits - (uint)((index - HalfGrid) / 2), index % 2 != 0);

    private static double DoubleAcosInput(int index) => index < HalfGrid
        ? DoubleDyadic(index - HalfGrid / 2, GridFractionBits - 2)
        : DoubleWithSign(DoubleOneBits - (ulong)((index - HalfGrid) / 2), index % 2 != 0);

    // Log2 uses positive finite magnitudes and consecutive representable values on both sides of one.
    private static float SingleLog2Input(int index) => BitConverter.UInt32BitsToSingle(index < HalfGrid
        ? SingleMagnitudeBits((uint)(index + 1))
        : SingleOneBits - HalfGrid / 2 + (uint)(index - HalfGrid));

    private static double DoubleLog2Input(int index) => BitConverter.UInt64BitsToDouble(index < HalfGrid
        ? DoubleMagnitudeBits((ulong)(index + 1))
        : DoubleOneBits - HalfGrid / 2 + (ulong)(index - HalfGrid));

    // Pow crosses 256 positive dyadic bases from 1/128 to nine with 256 dyadic exponents from -16 to 15 7/8.
    private static int PowBaseNumerator(int index)
    {
        int row = index / PowGridSide;
        return row < 128 ? row + 1 : 128 + (row - 127) * 8;
    }

    private static int PowExponentNumerator(int index) => index % PowGridSide - 128;

    private static float SingleDyadic(int numerator, int denominatorPower) =>
        SingleWithSign((uint)DyadicMagnitudeBits(numerator, denominatorPower, 23, 127), numerator < 0);

    private static double DoubleDyadic(int numerator, int denominatorPower) =>
        DoubleWithSign(DyadicMagnitudeBits(numerator, denominatorPower, 52, 1023), numerator < 0);

    // The scaled integers used by the grids encode exactly representable normals or zero.
    private static ulong DyadicMagnitudeBits(int numerator, int denominatorPower, int fractionWidth, int exponentBias)
    {
        uint magnitude = (uint)Math.Abs(numerator);
        if (magnitude == 0)
            return 0;

        int leadingBit = BitOperations.Log2(magnitude);
        ulong fraction = (ulong)(magnitude ^ (1u << leadingBit)) << (fractionWidth - leadingBit);
        ulong exponent = (ulong)(leadingBit - denominatorPower + exponentBias) << fractionWidth;
        return exponent | fraction;
    }

    private static float SingleWithSign(uint magnitude, bool negative) =>
        BitConverter.UInt32BitsToSingle(magnitude | (negative ? SingleSignBit : 0));

    private static double DoubleWithSign(ulong magnitude, bool negative) =>
        BitConverter.UInt64BitsToDouble(magnitude | (negative ? DoubleSignBit : 0));

    private static void TraceSpecials(WorldTraceWriter trace)
    {
        ReadOnlySpan<uint> singles =
        [
            0xFFC0_0000, 0xFF80_0000, 0x7F80_0000, SingleSignBit, 0, SingleSignBit | 1, 1,
            0xC040_0000, 0xC000_0000, 0xBF80_0000, 0x3F00_0000, SingleOneBits - 1, SingleOneBits, SingleOneBits + 1,
            0x4000_0000, 0x4040_0000, 0xCB80_0000, 0x4B80_0000, 0xFB80_0000, 0x7B80_0000, 0xFF7F_FFFF, 0x7F7F_FFFF,
        ];
        foreach (uint valueBits in singles)
        {
            float value = BitConverter.UInt32BitsToSingle(valueBits);
            AddSingle(khaoz_worldmath_expf(value));
            AddSingle(khaoz_worldmath_sinf(value));
            AddSingle(khaoz_worldmath_cosf(value));
            AddSingle(khaoz_worldmath_acosf(value));
            foreach (uint exponentBits in singles)
                AddSingle(khaoz_worldmath_powf(value, BitConverter.UInt32BitsToSingle(exponentBits)));
            AddSingle(khaoz_worldmath_log2f(value));
        }

        ReadOnlySpan<ulong> doubles =
        [
            0xFFF8_0000_0000_0000, 0xFFF0_0000_0000_0000, 0x7FF0_0000_0000_0000, DoubleSignBit, 0, DoubleSignBit | 1, 1,
            0xC008_0000_0000_0000, 0xC000_0000_0000_0000, 0xBFF0_0000_0000_0000, 0x3FE0_0000_0000_0000,
            DoubleOneBits - 1, DoubleOneBits, DoubleOneBits + 1, 0x4000_0000_0000_0000, 0x4008_0000_0000_0000,
            0xFE70_0000_0000_0000, 0x7E70_0000_0000_0000, 0xFFEF_FFFF_FFFF_FFFF, 0x7FEF_FFFF_FFFF_FFFF,
        ];
        foreach (ulong valueBits in doubles)
        {
            double value = BitConverter.UInt64BitsToDouble(valueBits);
            AddDouble(khaoz_worldmath_exp(value));
            AddDouble(khaoz_worldmath_sin(value));
            AddDouble(khaoz_worldmath_cos(value));
            AddDouble(khaoz_worldmath_acos(value));
            foreach (ulong exponentBits in doubles)
                AddDouble(khaoz_worldmath_pow(value, BitConverter.UInt64BitsToDouble(exponentBits)));
            AddDouble(khaoz_worldmath_log2(value));
        }

        // The math contract specifies NaN results without specifying their sign or payload.
        void AddSingle(float value) => trace.Add(float.IsNaN(value) ? 0x7FC0_0000 : BitConverter.SingleToInt32Bits(value));
        void AddDouble(double value) => trace.Add(double.IsNaN(value) ? 0x7FF8_0000_0000_0000 : BitConverter.DoubleToInt64Bits(value));
    }
}
