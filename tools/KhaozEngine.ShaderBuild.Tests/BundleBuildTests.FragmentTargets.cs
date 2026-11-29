using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed partial class BundleBuildTests
{
    internal const string FragmentTargetProgram = "fragmentTargets.precision";

    [Fact]
    public void Target_defines_select_local_metal_half_math_and_preserve_the_graphics_abi()
    {
        var folder = CopyFragmentTargetFixture(Path.Combine(_folder, "fragmentTargets"));
        var (exit, error, bytes) = Build(folder);
        Assert.True(exit == 0, error);
        using var stream = new MemoryStream(bytes);
        var bundle = GpuShaderBundle.Load(stream, "fragment-targets");
        var baseline = bundle.Get(FragmentTargetProgram);
        var targeted = bundle.Get(FragmentTargetProgram, "targeted");
        var full = bundle.Get(FragmentTargetProgram, "full");
        var empty = bundle.Get(FragmentTargetProgram, "empty");

        AssertStageBytesEqual(baseline.Vertex, targeted.Vertex);
        AssertStageBytesEqual(baseline.Vertex, empty.Vertex);
        AssertStageBytesEqual(baseline.Fragment, empty.Fragment);
        Assert.False(baseline.Vertex.Spirv.Span.SequenceEqual(full.Vertex.Spirv.Span));
        Assert.False(baseline.Fragment.Spirv.Span.SequenceEqual(full.Fragment.Spirv.Span));
        Assert.True(full.Fragment.Spirv.Span.SequenceEqual(targeted.Fragment.Spirv.Span));
        Assert.Equal(full.Fragment.Hlsl, targeted.Fragment.Hlsl);
        Assert.DoesNotMatch(@"\b(?:half|min16float|float16_t)\d*\b", full.Fragment.Hlsl);
        Assert.Contains(" * ", full.Fragment.Hlsl);
        AssertSpirvUsesFloat32Multiply(targeted.Fragment.Spirv.Span);
        Assert.Matches(@"half4\(.+\)\s*\*\s*half4\(", targeted.Fragment.Msl);
        Assert.DoesNotMatch(@"\bhalf4\b", full.Fragment.Msl);

        var expected = new GpuShaderBinding[]
        {
            new("sourceTexture", 0, 0, GpuResourceKind.TextureReadOnly, 0, 0),
            new("sourceSampler", 0, 1, GpuResourceKind.Sampler, 0, 0),
            new("parameters", 1, 0, GpuResourceKind.UniformBuffer, 0, 0),
        };
        Assert.Equal(expected, targeted.Bindings);
        AssertEmittedResourceSlots(targeted.Vertex.Msl, targeted.Vertex.Hlsl, expected);
        AssertEmittedResourceSlots(targeted.Fragment.Msl, targeted.Fragment.Hlsl, expected);
        Assert.Matches(@"float2\s+\w+\s*:\s*TEXCOORD0;\s+float4\s+\w+\s*:\s*(?i:SV_Position);", targeted.Vertex.Hlsl);
        Assert.Matches(@"float2\s+\w+\s*:\s*TEXCOORD0;", targeted.Fragment.Hlsl);
        Assert.Matches(@"float4\s+fragmentMain\([^\n]+\)\s*:\s*SV_TARGET\b", targeted.Fragment.Hlsl);
        Assert.Matches(@"float4\s+\w+\s*\[\[color\(0\)\]\]", targeted.Fragment.Msl);
    }

    [Theory]
    [InlineData("metal", "WIDEN_INPUT", "uv", null)]
    [InlineData("hlsl", "MOVE_OUTPUT", "return value", null)]
    [InlineData("spirv", "MOVE_OUTPUT", "return value", null)]
    [InlineData("metal", "EXPAND_CONSTANTS", null, "parameters")]
    public void A_target_define_cannot_change_the_fragment_abi(string target, string macro, string? varying, string? parameter)
    {
        var folder = CopyFragmentTargetFixture(Path.Combine(_folder, "mutation"));
        var path = Path.Combine(folder, "programs.json");
        const string sharedGain = """ "SHARED_GAIN":"3.0" """;
        string Manifest(string defines) => $$"""
            {"programs":[{"id":"shape","source":"precision.slang","vertex":"vertexMain","fragment":"fragmentMain",
              "variants":[{"name":"",{{defines}}}]}]}
            """;

        File.WriteAllText(path, Manifest($$""" "defines":{ {{sharedGain}} } """));
        Assert.NotEmpty(CompileTargetFixture(path));

        File.WriteAllText(path, Manifest($$"""
            "defines":{ {{sharedGain}} }, "fragmentTargetDefines":{"{{target}}":{"{{macro}}":"1"} }
            """));
        var refusal = Assert.Throws<ShaderBuildException>(() => CompileTargetFixture(path));
        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal("shape", refusal.ProgramId);
        Assert.Equal("fragmentMain", refusal.EntryPoint);
        Assert.Equal(varying, refusal.Varying);
        Assert.Equal(parameter, refusal.Parameter);
    }

    private static byte[] CompileTargetFixture(string manifest) =>
        ShaderBundleBuilder.Build(manifest, PinnedSlangc.Value, "2026.23", Environment.GetEnvironmentVariable, TextWriter.Null);

    internal static string CopyFragmentTargetFixture(string folder) =>
        CopyFixtures(Path.Combine(AppContext.BaseDirectory, "Fixtures", "fragmentTargets"), folder, crlf: false,
            "programs.json", "precision.slang");

    private static void AssertStageBytesEqual(GpuShaderStageCode expected, GpuShaderStageCode actual)
    {
        Assert.Equal(expected.EntryPoint, actual.EntryPoint);
        Assert.True(expected.Spirv.Span.SequenceEqual(actual.Spirv.Span));
        Assert.Equal(expected.Msl, actual.Msl);
        Assert.Equal(expected.Hlsl, actual.Hlsl);
    }

    private static void AssertSpirvUsesFloat32Multiply(ReadOnlySpan<byte> bytes)
    {
        const ushort opTypeFloat = 22;
        const ushort opFMul = 133;
        var hasMultiply = false;
        var hasFloat32 = false;
        for (var offset = 20; offset < bytes.Length;)
        {
            var instruction = BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
            var wordCount = (int)(instruction >> 16);
            Assert.InRange(wordCount, 1, (bytes.Length - offset) / 4);
            switch ((ushort)instruction)
            {
                case opTypeFloat:
                    Assert.Equal(32u, BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + 8)..]));
                    hasFloat32 = true;
                    break;
                case opFMul:
                    hasMultiply = true;
                    break;
            }
            offset += wordCount * 4;
        }
        Assert.True(hasFloat32 && hasMultiply);
    }
}
