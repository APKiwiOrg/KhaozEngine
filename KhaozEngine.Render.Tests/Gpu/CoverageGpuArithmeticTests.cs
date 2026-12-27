using System;
using System.IO;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class CoverageGpuArithmeticTests(ITestOutputHelper output)
{
    internal static readonly GpuShaderCompileOptions Precise = new(PreciseMath: true);

    [Fact]
    public void Inventory_words_and_precise_lowering_are_pinned()
    {
        uint[] inputs = CoverageGpuArithmeticProbe.Inputs();
        AssertPinnedWords(inputs, CoverageGpuArithmeticProbe.Reference(inputs));
        GpuComputeProgram program = CoverageGpuArithmeticProbe.Program();
        byte[] spirv = program.Compute.Spirv.ToArray();
        Assert.Equal(0, CoverageArithmeticSpirvAudit.MissingSites(spirv, output));
        var words = MemoryMarshal.Cast<byte, uint>(spirv.AsSpan());
        var filtered = new uint[words.Length];
        words[..5].CopyTo(filtered);
        int written = 5;
        for (int at = 5; at < words.Length;)
        {
            int length = (int)(words[at] >> 16);
            if ((words[at] & 65535) != 71 || words[at + 2] != 42)
            {
                words.Slice(at, length).CopyTo(filtered.AsSpan(written));
                written += length;
            }
            at += length;
        }
        byte[] unqualified = MemoryMarshal.AsBytes(filtered.AsSpan(0, written)).ToArray();
        Assert.True(CoverageArithmeticSpirvAudit.MissingSites(unqualified, output) > 0);
        string hlsl = program.Compute.Hlsl;
        string msl = program.Compute.Msl;
        Assert.True(program.PreciseMath);
        Assert.Contains("precise float ", hlsl);
        Assert.Contains("fma(", msl);
        Assert.False(MslCompilePin.FastMathEnabledFor(MetalShaderStage.Compute, Precise));
        Assert.Equal(0x00002000u, D3D11ShaderCompileFlags.For(D3D11ShaderStage.Compute, 0, Precise));
        string? directory = Environment.GetEnvironmentVariable("KE_SHADER_CORPUS_DUMP");
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, "CoverageArithmetic.compute.spirv"), spirv);
            File.WriteAllBytes(Path.Combine(directory, "CoverageArithmetic.unqualified.spirv"), unqualified);
            File.WriteAllText(Path.Combine(directory, "CoverageArithmetic.compute.hlsl"), hlsl);
            File.WriteAllText(Path.Combine(directory, "CoverageArithmetic.compute.msl"), msl);
        }
        output.WriteLine("Bundled SPIR-V NoContraction, HLSL precise, FXC IEEE_STRICTNESS=0x2000, MSL fast math off");
    }

    [Theory]
    [InlineData(3, 0x7fc00000u, 0x7fffffffu, true)]
    [InlineData(5, 0x7fc00000u, 0xffc00000u, true)]
    [InlineData(18, 0x7fc00000u, 0xffc00000u, true)]
    [InlineData(32, 0x7fc00000u, 0xffc00000u, true)]
    [InlineData(6, 0x7fc00000u, 0xffc00000u, false)]
    [InlineData(7, 0xffc00000u, 0x7fc00000u, false)]
    [InlineData(8, 0x7fc00000u, 0x7fffffffu, false)]
    [InlineData(9, 0x7fc00000u, 0x7fffffffu, false)]
    [InlineData(10, 0x7fc00000u, 0x7fffffffu, false)]
    [InlineData(3, 0x7fc00000u, 0x3f800000u, false)]
    [InlineData(3, 0x7fc00000u, 0x7f800000u, false)]
    [InlineData(3, 0x3f800000u, 0x7fc00000u, false)]
    [InlineData(3, 0x00000000u, 0x80000000u, false)]
    [InlineData(0, 0x7fc00000u, 0x7fffffffu, false)]
    [InlineData(35, 0x7fc00000u, 0x7fffffffu, false)]
    [InlineData(36, 0x7fc00000u, 0x7fffffffu, false)]
    public void Only_a_NaN_from_arithmetic_may_have_other_bits(int field, uint expected, uint actual, bool matches)
        => Assert.Equal(matches, CoverageGpuArithmeticProbe.Matches(field, expected, actual));

    internal static void AssertPinnedWords(uint[] inputs, uint[] words)
    {
        uint At(uint a, uint b, int field)
        {
            for (int row = 0; row < inputs[0]; row++)
                if (inputs[1 + row * CoverageGpuArithmeticProbe.InputWords] == a && inputs[1 + row * CoverageGpuArithmeticProbe.InputWords + 3] == b)
                    return words[row * CoverageGpuArithmeticProbe.OutputWords + field];
            throw new InvalidOperationException("Missing pinned input row");
        }
        uint flushNegativeSmallestNormal = At(0x80800000u, 0u, 0);
        uint flushNextNormal = At(0x00800001u, 0u, 0);
        uint minPositiveNegativeZero = At(0u, 0x80000000u, 8);
        uint maxPositiveNegativeZero = At(0u, 0x80000000u, 9);
        uint clampNegativeZeroToPositiveZero = At(0x80000000u, 0u, 10);
        uint separateMultiplyAdd = At(0x3f800001u, 0x3f7ffffeu, 18);
        bool nanFinite = At(0x7fc00000u, 0x3f800000u, 11) != 0;
        bool nanNotEqual = At(0x7fc00000u, 0x3f800000u, 17) != 0;
        Assert.Equal(0x80000000u, flushNegativeSmallestNormal);
        Assert.Equal(0x00800001u, flushNextNormal);
        Assert.Equal(0x80000000u, minPositiveNegativeZero);
        Assert.Equal(0u, maxPositiveNegativeZero);
        Assert.Equal(0x80000000u, clampNegativeZeroToPositiveZero);
        Assert.Equal(0u, separateMultiplyAdd); // (0x3f800001 * 0x3f7ffffe) + -1
        Assert.False(nanFinite);
        Assert.True(nanNotEqual);
        // WARP must not let the infinite Z lane poison the selected finite X lane.
        Assert.Equal(0xbfffffffu, At(0u, 0x7f7fffffu, 21));
        Assert.Equal(0xff800000u, At(0u, 0x7f7fffffu, 23));
        int firstVectorRow = (int)inputs[0] - CoverageGpuArithmeticProbe.VectorCases.Length;
        for (int row = 0; row < CoverageGpuArithmeticProbe.VectorCases.Length; row++)
        {
            var literal = CoverageGpuArithmeticProbe.VectorCases[row];
            Assert.Equal(literal.Equal, words[(firstVectorRow + row) * CoverageGpuArithmeticProbe.OutputWords + 33]);
            Assert.Equal(literal.Finite, words[(firstVectorRow + row) * CoverageGpuArithmeticProbe.OutputWords + 34]);
        }
        Assert.Equal(0u, At(0x00800000u, 0u, 0));
        Assert.Equal(0u, At(0x00800001u, 0x00800002u, 4) & 0x7fffffffu);
        Assert.Equal(0u, At(0x00800001u, 0x3f7ffffeu, 5));
        Assert.Equal(0x00800001u, At(0x00800001u, 0x3f800000u, 5));
    }
}
