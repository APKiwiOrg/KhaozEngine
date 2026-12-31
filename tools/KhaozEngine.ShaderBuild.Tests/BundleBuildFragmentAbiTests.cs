using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class BundleBuildFragmentAbiTests : BundleBuildCase, IClassFixture<CleanShaderStages>
{
    private readonly CleanShaderStages _clean;

    public BundleBuildFragmentAbiTests(CleanShaderStages clean) => _clean = clean;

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
        Assert.NotEmpty(_clean.Build(path));

        var targets = target == "all" ? ["spirv", "metal", "hlsl"] : new[] { target };
        var targetDefines = targets.ToDictionary(name => name, _ => new Dictionary<string, string> { [macro] = "1" });
        File.WriteAllText(path, Manifest($$"""
            "defines":{ {{sharedGain}} }, "fragmentTargetDefines":{{JsonSerializer.Serialize(targetDefines)}}
            """));
        var refusal = Assert.Throws<ShaderBuildException>(() => _clean.Build(path));
        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal("shape", refusal.ProgramId);
        Assert.Equal("fragmentMain", refusal.EntryPoint);
        Assert.Equal(varying, refusal.Varying);
        Assert.Equal(parameter, refusal.Parameter);
    }

    [Theory]
    [InlineData("preserver", new[] { 4, 4, 1, 1 })]
    [InlineData("opaque", new[] { 4, 4, 1, 2, 1, 4 })]
    public void Literal_model_outputs_keep_locations_and_float_widths_on_every_target(string variant, int[] components)
    {
        var (exit, error, bytes) = _clean.ModelOutputs;
        Assert.True(exit == 0, error);
        Assert.Equal(string.Empty, error);
        using var stream = new MemoryStream(bytes);
        var program = GpuShaderBundle.Load(stream, "model-outputs-test").Get("model-outputs", variant);
        var expected = components.Select((width, location) => (location, width)).ToArray();
        Assert.Equal(expected, ReadTextOutputs(program.Fragment.Hlsl,
            @"\b(?<type>\w+)\s+\w+\s*:\s*SV_Target(?<location>\d+)\b"));
        Assert.Equal(expected, ReadTextOutputs(program.Fragment.Msl,
            @"\b(?<type>\w+)\s+\w+\s*\[\[color\((?<location>\d+)\)\]\]"));
        Assert.Equal(expected, ReadSpirvOutputs(program.Fragment.Spirv.Span));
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

    private static (int Location, int Components)[] ReadTextOutputs(string source, string pattern) =>
        Regex.Matches(source, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            .Select(match => (Location: int.Parse(match.Groups["location"].Value, CultureInfo.InvariantCulture),
                Components: match.Groups["type"].Value switch
                {
                    "float" => 1,
                    "float2" => 2,
                    "float3" => 3,
                    "float4" => 4,
                    _ => throw new InvalidOperationException($"Unexpected fragment output type '{match.Groups["type"].Value}'."),
                }))
            .OrderBy(output => output.Location).ToArray();

    private static (int Location, int Components)[] ReadSpirvOutputs(ReadOnlySpan<byte> bytes)
    {
        const uint typeFloat = 22, typeVector = 23, typePointer = 32, variable = 59, decorate = 71;
        const uint locationDecoration = 30, outputStorage = 3;
        var floats = new Dictionary<uint, uint>();
        var vectors = new Dictionary<uint, (uint Scalar, uint Components)>();
        var pointers = new Dictionary<uint, uint>();
        var outputs = new Dictionary<uint, uint>();
        var locations = new Dictionary<uint, int>();
        Assert.Equal(0x07230203u, ReadWord(bytes, 0));
        for (var offset = 20; offset < bytes.Length;)
        {
            var instruction = ReadWord(bytes, offset);
            var wordCount = (int)(instruction >> 16);
            Assert.InRange(wordCount, 1, (bytes.Length - offset) / 4);
            var operands = bytes.Slice(offset + 4, (wordCount - 1) * 4);
            switch (instruction & 0xffff)
            {
                case typeFloat: floats.Add(ReadWord(operands, 0), ReadWord(operands, 4)); break;
                case typeVector: vectors.Add(ReadWord(operands, 0), (ReadWord(operands, 4), ReadWord(operands, 8))); break;
                case typePointer: pointers.Add(ReadWord(operands, 0), ReadWord(operands, 8)); break;
                case variable when ReadWord(operands, 8) == outputStorage:
                    outputs.Add(ReadWord(operands, 4), ReadWord(operands, 0));
                    break;
                case decorate when ReadWord(operands, 4) == locationDecoration:
                    locations.Add(ReadWord(operands, 0), (int)ReadWord(operands, 8));
                    break;
            }
            offset += wordCount * 4;
        }

        return outputs.Select(output =>
        {
            uint type = pointers[output.Value];
            var (scalar, components) = vectors.TryGetValue(type, out var vector) ? vector : (type, 1u);
            Assert.Equal(32u, floats[scalar]);
            return (Location: locations[output.Key], Components: (int)components);
        }).OrderBy(output => output.Location).ToArray();
    }
}
