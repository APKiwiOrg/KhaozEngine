using System;
using System.IO;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Trace;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Tests.WorldData;

public sealed class MathTraceTests
{
    private const int GridSize = 65_536;
    private const int HalfGrid = GridSize / 2;
    private const int PowGridSide = 256;
    private const int SingleOneBits = 0x3F80_0000;
    private const long DoubleOneBits = 0x3FF0_0000_0000_0000;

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
            trace.Add(khaoz_worldmath_powf((float)PowBase(i), (float)PowExponent(i)));
        TraceSingle("log2f", SingleLog2Input, khaoz_worldmath_log2f);

        TraceDouble("exp", DoubleExpInput, khaoz_worldmath_exp);
        TraceDouble("sin", DoubleTrigInput, khaoz_worldmath_sin);
        TraceDouble("cos", DoubleTrigInput, khaoz_worldmath_cos);
        TraceDouble("acos", DoubleAcosInput, khaoz_worldmath_acos);
        trace.Step("pow");
        for (int i = 0; i < GridSize; i++)
            trace.Add(khaoz_worldmath_pow(PowBase(i), PowExponent(i)));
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
    private static float SingleExpInput(int index) => -104f + index * (194f / GridSize);
    private static double DoubleExpInput(int index) => -752d + index * (1464d / GridSize);

    // Trig uses both signs of the same finite bit patterns, including the subnormal exponent.
    private static float SingleTrigInput(int index)
    {
        float magnitude = SingleMagnitude((uint)(index / 2 + 1));
        return index % 2 == 0 ? magnitude : -magnitude;
    }

    private static double DoubleTrigInput(int index)
    {
        double magnitude = DoubleMagnitude((ulong)(index / 2 + 1));
        return index % 2 == 0 ? magnitude : -magnitude;
    }

    // Cycle through exponent fields and vary the significand with an odd integer stride.
    private static float SingleMagnitude(uint index)
    {
        uint exponent = index % 255 << 23;
        uint significand = unchecked(index * 0x9E37_79B9) & 0x007F_FFFF;
        return BitConverter.UInt32BitsToSingle(exponent | significand);
    }

    private static double DoubleMagnitude(ulong index)
    {
        ulong exponent = index % 2047 << 52;
        ulong significand = unchecked(index * 0x9E37_79B9_7F4A_7C15) & 0x000F_FFFF_FFFF_FFFF;
        return BitConverter.UInt64BitsToDouble(exponent | significand);
    }

    // Acos spends half the grid evenly across [-1, 1) and half on the closest inputs inside either endpoint.
    private static float SingleAcosInput(int index) => index < HalfGrid
        ? index / (HalfGrid / 2f) - 1f
        : (index % 2 == 0 ? 1f : -1f) * BitConverter.Int32BitsToSingle(SingleOneBits - (index - HalfGrid) / 2);

    private static double DoubleAcosInput(int index) => index < HalfGrid
        ? index / (HalfGrid / 2d) - 1d
        : (index % 2 == 0 ? 1d : -1d) * BitConverter.Int64BitsToDouble(DoubleOneBits - (index - HalfGrid) / 2);

    // Log2 uses positive finite magnitudes and consecutive representable values on both sides of one.
    private static float SingleLog2Input(int index) => index < HalfGrid
        ? SingleMagnitude((uint)(index + 1))
        : BitConverter.Int32BitsToSingle(SingleOneBits + (index - 3 * GridSize / 4));

    private static double DoubleLog2Input(int index) => index < HalfGrid
        ? DoubleMagnitude((ulong)(index + 1))
        : BitConverter.Int64BitsToDouble(DoubleOneBits + (index - 3 * GridSize / 4));

    // Pow crosses 256 positive dyadic bases from 1/128 to nine with 256 dyadic exponents from -16 to 15 7/8.
    private static double PowBase(int index)
    {
        int row = index / PowGridSide;
        return row < 128 ? (row + 1) / 128d : 1d + (row - 127) / 16d;
    }

    private static double PowExponent(int index) => (index % PowGridSide - 128) / 8d;

    private static void TraceSpecials(WorldTraceWriter trace)
    {
        float hugeSingle = BitConverter.Int32BitsToSingle(0x7B80_0000);
        float[] singles =
        [
            float.NaN, float.NegativeInfinity, float.PositiveInfinity, -0f, 0f, -float.Epsilon, float.Epsilon,
            -3f, -2f, -1f, 0.5f, float.BitDecrement(1f), 1f, float.BitIncrement(1f), 2f, 3f,
            -16_777_216f, 16_777_216f, -hugeSingle, hugeSingle, -float.MaxValue, float.MaxValue,
        ];
        foreach (float value in singles)
        {
            AddSingle(khaoz_worldmath_expf(value));
            AddSingle(khaoz_worldmath_sinf(value));
            AddSingle(khaoz_worldmath_cosf(value));
            AddSingle(khaoz_worldmath_acosf(value));
            foreach (float exponent in singles)
                AddSingle(khaoz_worldmath_powf(value, exponent));
            AddSingle(khaoz_worldmath_log2f(value));
        }

        double hugeDouble = BitConverter.Int64BitsToDouble(0x7E70_0000_0000_0000);
        double[] doubles =
        [
            double.NaN, double.NegativeInfinity, double.PositiveInfinity, -0d, 0d, -double.Epsilon, double.Epsilon,
            -3d, -2d, -1d, 0.5d, double.BitDecrement(1d), 1d, double.BitIncrement(1d), 2d, 3d,
            -hugeDouble, hugeDouble, -double.MaxValue, double.MaxValue,
        ];
        foreach (double value in doubles)
        {
            AddDouble(khaoz_worldmath_exp(value));
            AddDouble(khaoz_worldmath_sin(value));
            AddDouble(khaoz_worldmath_cos(value));
            AddDouble(khaoz_worldmath_acos(value));
            foreach (double exponent in doubles)
                AddDouble(khaoz_worldmath_pow(value, exponent));
            AddDouble(khaoz_worldmath_log2(value));
        }

        // The math contract specifies NaN results without specifying their sign or payload.
        void AddSingle(float value) => trace.Add(float.IsNaN(value) ? 0x7FC0_0000 : BitConverter.SingleToInt32Bits(value));
        void AddDouble(double value) => trace.Add(double.IsNaN(value) ? 0x7FF8_0000_0000_0000 : BitConverter.DoubleToInt64Bits(value));
    }
}
