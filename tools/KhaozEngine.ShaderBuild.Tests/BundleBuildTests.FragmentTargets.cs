using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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
    [InlineData("metal", "MOVE_OUTPUT", "SV_Target0", null)]
    [InlineData("hlsl", "MOVE_OUTPUT", "SV_Target0", null)]
    [InlineData("all", "MOVE_OUTPUT", "SV_Target0", null)]
    [InlineData("spirv", "MOVE_VULKAN_OUTPUT", "SV_Target0", null)]
    [InlineData("spirv", "FLAT_INPUT", "TEXCOORD0", null)]
    [InlineData("spirv", "NOPERSPECTIVE_INPUT", "TEXCOORD0", null)]
    [InlineData("metal", "CENTROID_INPUT", "TEXCOORD0", null)]
    [InlineData("hlsl", "SAMPLE_INPUT", "TEXCOORD0", null)]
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

        var targets = target == "all" ? ["spirv", "metal", "hlsl"] : new[] { target };
        var targetDefines = targets.ToDictionary(name => name, _ => new Dictionary<string, string> { [macro] = "1" });
        File.WriteAllText(path, Manifest($$"""
            "defines":{ {{sharedGain}} }, "fragmentTargetDefines":{{JsonSerializer.Serialize(targetDefines)}}
            """));
        var refusal = Assert.Throws<ShaderBuildException>(() => CompileTargetFixture(path));
        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal("shape", refusal.ProgramId);
        Assert.Equal("fragmentMain", refusal.EntryPoint);
        Assert.Equal(varying, refusal.Varying);
        Assert.Equal(parameter, refusal.Parameter);
    }

    [Theory]
    [InlineData("FLAT_INPUT")]
    [InlineData("CENTROID_INPUT")]
    [InlineData("SAMPLE_INPUT")]
    [InlineData("INTEGER_SCALAR_INPUT")]
    [InlineData("INTEGER_INPUT")]
    [InlineData("INTEGER_ARRAY_INPUT")]
    public void Equivalent_emitted_input_interpolation_allows_target_defines(string macro)
    {
        var folder = CopyFragmentTargetFixture(Path.Combine(_folder, "interpolation"));
        var path = Path.Combine(folder, "programs.json");
        var metalDefine = macro is "INTEGER_SCALAR_INPUT" or "INTEGER_ARRAY_INPUT" ? "INTERPOLATION_PROBE" : "USE_HALF";
        File.WriteAllText(path, $$"""
            {"programs":[{"id":"interpolation","source":"precision.slang","vertex":"vertexMain","fragment":"fragmentMain",
              "variants":[{"name":"","defines":{"SHARED_GAIN":"3.0","{{macro}}":"1"},
                "fragmentTargetDefines":{"metal":{"{{metalDefine}}":"1"} } }]}]}
            """);

        Assert.NotEmpty(CompileTargetFixture(path));
    }

    [Fact]
    public void A_comment_in_emitted_hlsl_cannot_replace_the_fragment_definition()
    {
        var folder = CopyFragmentTargetFixture(Path.Combine(_folder, "entry-comment"));
        var path = Path.Combine(folder, "programs.json");
        string Manifest(string targetDefines) => $$$"""
            {"programs":[{"id":"commented","source":"precision.slang","vertex":"vertexMain","fragment":"fragmentMain",
              "variants":[{"name":"","defines":{"SHARED_GAIN":"3.0","HLSL_ENTRY_COMMENT":"1"}{{{targetDefines}}}}]}]}
            """;
        GpuShaderStageCode BuildFragment(string targetDefines)
        {
            File.WriteAllText(path, Manifest(targetDefines));
            using var stream = new MemoryStream(CompileTargetFixture(path));
            return GpuShaderBundle.Load(stream, "entry-comment").Get("commented").Fragment;
        }

        var original = BuildFragment("");
        Assert.Matches(@"/\*\s*float4 fragmentMain\(\) : SV_Target7[^\r\n]*\s*\*/", original.Hlsl);
        AssertStageBytesEqual(original, BuildFragment(""", "fragmentTargetDefines":{"metal":{"COMMENT_PROBE":"1"}} """));

        var refusal = Assert.Throws<ShaderBuildException>(
            () => BuildFragment(""", "fragmentTargetDefines":{"hlsl":{"MOVE_OUTPUT":"1"}} """));
        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal("commented", refusal.ProgramId);
        Assert.Equal("fragmentMain", refusal.EntryPoint);
        Assert.Equal("SV_Target0", refusal.Varying);
    }

    [Fact]
    public void Metal_signature_uses_the_entry_definition_and_exact_attribute_names()
    {
        const string source = """
            struct HelperOutput
            {
                float4 ignored [[color(3)]];
            };
            struct InnerOutput
            {
                float4 colorValue [[vendor::color(7), color(0)]];
            };
            struct FragmentOutput
            {
                InnerOutput result;
            };
            struct InnerInput
            {
                // float2 ignored [[flat, user(TEXCOORD_4)]];
                [[flat]] float2 uv [[vendor::user(TEXCOORD_7), user(TEXCOORD)]];
                array<array<uint2, int(2)>, int(2)> samples [[user(TEXCOORD_1)]];
            };
            struct FragmentInput
            {
                InnerInput varyings;
            };
            constant char helperText[] = "\
            [[fragment]] HelperOutput fragmentMain() { return {}; }\
            ";
            HelperOutput fragmentMain(float2 ignored [[user(TEXCOORD_8)]]);
            HelperOutput fragmentMainOther() { return {}; }
            [[fragment]] FragmentOutput fragmentMain(FragmentInput input [[stage_in]]) { return {}; }
            HelperOutput fragmentMain(uint ignored) { return {}; }
            """;

        var signature = TextShaderSignature.ReadFragment("fragmentMain", source, metal: true);

        Assert.Equal([0u], signature.Colors);
        Assert.Equal(
            [new KeyValuePair<uint, FragmentInterpolation>(0, FragmentInterpolation.Flat), new(1, FragmentInterpolation.Flat)],
            signature.Inputs.OrderBy(pair => pair.Key));
    }

    [Fact]
    public void Hlsl_overload_selection_follows_nested_interface_semantics()
    {
        const string source = """
            struct InnerInput { uint2 samples[2] : TEXCOORD0; };
            struct PixelInput { InnerInput input; };
            struct InnerOutput { float4 color : SV_Target1; };
            struct PixelOutput { InnerOutput output; };
            float4 fragmentMain(uint helper) { return float4(helper); } PixelOutput fragmentMain(PixelInput input) { return (PixelOutput)0; }
            """;

        var signature = TextShaderSignature.ReadFragment("fragmentMain", source, metal: false);

        Assert.Equal([1u], signature.Colors);
        Assert.Equal(new KeyValuePair<uint, FragmentInterpolation>(0, FragmentInterpolation.Flat), Assert.Single(signature.Inputs));
    }

    [Theory]
    [InlineData("METAL_ENTRY_OVERLOAD")]
    [InlineData("HLSL_ENTRY_OVERLOAD")]
    public void An_emitted_helper_overload_cannot_replace_the_fragment_entry(string define)
    {
        var manifest = CreateOverloadFixture();
        var original = BuildOverloadedFragment(manifest, define, "");
        if (define == "METAL_ENTRY_OVERLOAD")
            Assert.Matches(@"(?s)metal::ReviewProbeResult fragmentMain\(uint helperValue\).*?\[\[fragment\]\]\s+\w+\s+fragmentMain\(", original.Msl);
        else
            Assert.Matches(@"(?s)float4 fragmentMain\(uint helperValue\).*?float4 fragmentMain\(float2 [^)]*\)\s*:\s*SV_TARGET\b", original.Hlsl);

        AssertStageBytesEqual(original, BuildOverloadedFragment(manifest, define,
            """, "fragmentTargetDefines":{"metal":{"UNUSED_PROBE":"1"}} """));

        var refusal = Assert.Throws<ShaderBuildException>(() => BuildOverloadedFragment(manifest, define,
            """, "fragmentTargetDefines":{"hlsl":{"MOVE_OUTPUT":"1"}} """));
        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal("overloadProbe", refusal.ProgramId);
        Assert.Equal("fragmentMain", refusal.EntryPoint);
        Assert.Equal("SV_Target0", refusal.Varying);
    }

    [Fact]
    public void An_hlsl_carrier_with_two_possible_fragment_definitions_is_refused()
    {
        var manifest = CreateOverloadFixture();
        const string define = "HLSL_AMBIGUOUS_ENTRY";
        var original = BuildOverloadedFragment(manifest, define, "");
        Assert.Matches(@"(?s)fragmentMain\(uint helperValue : SV_SampleIndex\)\s*:\s*SV_Target0\b.*?fragmentMain\(float2 [^)]*\)\s*:\s*SV_TARGET\b", original.Hlsl);

        var refusal = Assert.Throws<ShaderBuildException>(() => BuildOverloadedFragment(manifest, define,
            """, "fragmentTargetDefines":{"metal":{"UNUSED_PROBE":"1"}} """));
        Assert.Equal(ShaderBuildFailure.AmbiguousFragmentEntryPoint, refusal.Failure);
        Assert.Equal("overloadProbe", refusal.ProgramId);
        Assert.Equal("fragmentMain", refusal.EntryPoint);
    }

    private string CreateOverloadFixture()
    {
        var folder = CopyFixtures(Path.Combine(AppContext.BaseDirectory, "Fixtures", "fragmentTargets"),
            Path.Combine(_folder, "entry-overload"), crlf: false, "entryOverload.slang");
        return Path.Combine(folder, "programs.json");
    }

    private static GpuShaderStageCode BuildOverloadedFragment(string manifest, string define, string targetDefines)
    {
        File.WriteAllText(manifest, $$$"""
            {"programs":[{"id":"overloadProbe","source":"entryOverload.slang","vertex":"vertexMain","fragment":"fragmentMain",
              "variants":[{"name":"","defines":{"{{{define}}}":"1"}{{{targetDefines}}}}]}]}
            """);
        using var stream = new MemoryStream(CompileTargetFixture(manifest));
        return GpuShaderBundle.Load(stream, "entry-overload").Get("overloadProbe").Fragment;
    }

    private static byte[] CompileTargetFixture(string manifest) =>
        ShaderBundleBuilder.Build(manifest, PinnedSlangc.Value, "2026.23", Environment.GetEnvironmentVariable, TextWriter.Null);

    internal static string CopyFragmentTargetFixture(string folder) =>
        CopyFixtures(Path.Combine(AppContext.BaseDirectory, "Fixtures", "fragmentTargets"), folder, crlf: false,
            "programs.json", "precision.slang");

    internal static void AssertStageBytesEqual(GpuShaderStageCode expected, GpuShaderStageCode actual)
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
