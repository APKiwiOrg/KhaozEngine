using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class BundleBuildEntrySelectionTests : BundleBuildCase, IClassFixture<CleanShaderStages>
{
    private readonly CleanShaderStages _clean;

    public BundleBuildEntrySelectionTests(CleanShaderStages clean) => _clean = clean;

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
            using var stream = new MemoryStream(_clean.Build(path));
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

        var signature = TextFragmentSignature.Read("fragmentMain", source, metal: true);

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

        var signature = TextFragmentSignature.Read("fragmentMain", source, metal: false);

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

    private GpuShaderStageCode BuildOverloadedFragment(string manifest, string define, string targetDefines)
    {
        File.WriteAllText(manifest, $$$"""
            {"programs":[{"id":"overloadProbe","source":"entryOverload.slang","vertex":"vertexMain","fragment":"fragmentMain",
              "variants":[{"name":"","defines":{"{{{define}}}":"1"}{{{targetDefines}}}}]}]}
            """);
        using var stream = new MemoryStream(_clean.Build(manifest));
        return GpuShaderBundle.Load(stream, "entry-overload").Get("overloadProbe").Fragment;
    }
}
