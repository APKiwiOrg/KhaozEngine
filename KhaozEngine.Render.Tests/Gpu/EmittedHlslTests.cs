using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Gpu;

/// <summary>What the shader build emits as HLSL, read as text from the bundles.</summary>
public sealed class EmittedHlslTests
{
    [Theory, MemberData(nameof(Render3D.CoverageGraphicsProgramTests.Programs), MemberType = typeof(Render3D.CoverageGraphicsProgramTests))]
    public void BundledCoverageProgramLinksOnlyTheInputsItReads(string id, string variant)
    {
        var program = Render3DShaderBundle.Get(id, variant);
        var vertex = EntrySignature(program.Vertex);
        Assert.Equal("SV_VertexID", vertex.Groups["semantic"].Value, ignoreCase: true);
        AssertHlslStageLinkage(program.Vertex, program.Fragment);
        foreach (var binding in program.Bindings.Where(binding => binding.Kind == GpuResourceKind.StructuredBufferReadOnly
            && (binding.Name != "CoveragePrevious" || id.EndsWith("-motion", StringComparison.Ordinal))))
            AssertRawStorageView(program, binding);
    }

    public static TheoryData<string, string> LitProgramKeys
    {
        get
        {
            var keys = new TheoryData<string, string> { { "litPacking.readback", "" } };
            var bundle = GpuShaderBundle.FromAssembly(typeof(Render3DShaderBundle).Assembly);
            foreach (var program in bundle.Programs.Where(program =>
                         program.Id.StartsWith("model.", StringComparison.Ordinal)
                         || program.Id.StartsWith("shadow.", StringComparison.Ordinal)
                         || program.Id.StartsWith("ground.", StringComparison.Ordinal)
                         || program.Id.StartsWith("foliage.", StringComparison.Ordinal)))
                keys.Add(program.Id, program.Variant);
            return keys;
        }
    }

    [Theory, MemberData(nameof(LitProgramKeys))]
    public void BundledLitProgramEmitsRawStorageViews(string id, string variant)
    {
        var program = id == "litPacking.readback"
            ? GpuShaderBundle.FromAssembly(typeof(EmittedHlslTests).Assembly).Get(id, variant)
            : Render3DShaderBundle.Get(id, variant);
        foreach (var binding in program.Bindings.Where(binding => binding.Kind == GpuResourceKind.StructuredBufferReadOnly))
            AssertRawStorageView(program, binding);
        Assert.DoesNotContain("StructuredBuffer<", program.Vertex.Hlsl + "\n" + program.Fragment.Hlsl, StringComparison.Ordinal);
    }

    public static TheoryData<string, string> GroundKeys()
    {
        var cases = new TheoryData<string, string>();
        foreach (var (id, variant) in BundledRender3DFragmentKeys.GroundKeys())
            cases.Add(id, variant);
        return cases;
    }

    [Theory, MemberData(nameof(GroundKeys))]
    public void BundledGroundVaryingsAreContiguousAndMatchBetweenStages(string id, string variant)
    {
        var program = Render3DShaderBundle.Get(id, variant);
        bool splat = id is "ground.splat" or "ground.splat-motion";
        int count = splat ? 5 : 8;
        if (id.EndsWith("-motion", StringComparison.Ordinal)) count += 2;
        var vertex = HlslVaryings(program.Vertex.Hlsl, EntrySignature(program.Vertex).Groups["output"].Value).ToArray();
        var fragment = HlslVaryings(program.Fragment.Hlsl, EntrySignature(program.Fragment).Groups["input"].Value).ToArray();
        Assert.Equal(Enumerable.Range(0, count).Select(location => $"TEXCOORD{location}").Append("SV_POSITION"),
            fragment.Select(field => field.Semantic));
        string[] flatSemantics = splat ? [] : ["TEXCOORD3", "TEXCOORD7"];
        Assert.Equal(flatSemantics, vertex.Where(field => field.Flat).Select(field => field.Semantic));
        Assert.Equal(flatSemantics, fragment.Where(field => field.Flat).Select(field => field.Semantic));
        Assert.Equal(vertex, fragment);
        Assert.All(fragment.Where(field => field.Semantic.StartsWith("TEXCOORD", StringComparison.Ordinal)),
            field => Assert.Contains(field.Type, new[] { "float3", "float4" }));
    }

    public static TheoryData<string> ShadowProgramIds => new(VulkanShaderBindingTableTests.ShadowPrograms
        .Select(row => row.Id).Concat(BundledRender3DFragmentKeys.FoliageCasterIds));

    [Theory, MemberData(nameof(ShadowProgramIds))]
    public void BundledShadowProgramKeepsTheHlslStageSignatures(string id)
    {
        var program = Render3DShaderBundle.Get(id);
        if (id == "shadow.point-clear")
        {
            const uint opCapability = 17, drawParameters = 4427;
            var instructions = new KhaozEngine.Gpu.Internal.SpirvLocalSize.Instructions(program.Vertex.Spirv.Span, id);
            while (instructions.MoveNext())
                Assert.False(instructions.Opcode == opCapability && instructions.Current[1] == drawParameters);
            return;
        }

        Assert.Equal(ShadowVertexSemantics(id), StructSemantics(program.Vertex.Hlsl, EntrySignature(program.Vertex).Groups["input"].Value));
        Assert.Equal(ShadowFragmentSemantics(id), StructSemantics(program.Fragment.Hlsl, EntrySignature(program.Fragment).Groups["input"].Value));
        AssertHlslStageLinkage(program.Vertex, program.Fragment);
    }

    [Fact]
    public void BundledShadowHlslLinkageRejectsAnUnproducedInterpolant()
    {
        var program = Render3DShaderBundle.Get("shadow.cascade-cutout-inverted");
        string output = EntrySignature(program.Vertex).Groups["output"].Value;
        Match declaration = ReadHlslStruct(program.Vertex.Hlsl, output);
        string changed = declaration.Value.Replace("TEXCOORD6;", "TEXCOORD7;", StringComparison.Ordinal);
        Assert.NotEqual(declaration.Value, changed);
        string hlsl = program.Vertex.Hlsl[..declaration.Index] + changed
            + program.Vertex.Hlsl[(declaration.Index + declaration.Length)..];
        var vertex = new GpuShaderStageCode(program.Vertex.EntryPoint, program.Vertex.Spirv, program.Vertex.Msl, hlsl);
        Assert.ThrowsAny<XunitException>(() => AssertHlslStageLinkage(vertex, program.Fragment));
    }

    [Theory]
    [InlineData("water.triangle")]
    [InlineData("water.clipmap-triangle")]
    [InlineData("water.bounded")]
    public void BundledWaterStorageUsesRawD3D11Declarations(string id)
    {
        var program = Render3DShaderBundle.Get(id);
        Assert.DoesNotMatch(@"\b(?:RW)?StructuredBuffer\s*<", program.Vertex.Hlsl);
        Assert.DoesNotMatch(@"\b(?:RW)?StructuredBuffer\s*<", program.Fragment.Hlsl);
        if (id == "water.bounded")
            Assert.Matches(@"\bByteAddressBuffer\s+BoundedWaterDomain\w*\s*:\s*register\(t7\)", program.Fragment.Hlsl);
        else
            Assert.DoesNotContain("ByteAddressBuffer", program.Fragment.Hlsl, StringComparison.Ordinal);
    }

    [Fact]
    public void TheOverlayMeshVertexSink_KeepsTheEmittedInputSignatureGapFree()
    {
        GpuShaderProgram program = Render3DShaderBundle.Get("effects.overlay-mesh");
        Assert.Equal(new uint[] { 0, 1, 2, 3, 4 }, StructSemantics(program.Vertex.Hlsl, "OverlayVertex"));
    }

    [Fact]
    public void TheEmittedSignatureParse_ReadsTheSemanticsItClaimsTo()
    {
        var program = GpuShaderBundle.FromAssembly(typeof(EmittedHlslTests).Assembly).Get("landing12Readers.signature");

        Assert.Equal(new uint[] { 0, 1 }, StructSemantics(program.Vertex.Hlsl, "VertexInput"));
        Assert.Equal(new uint[] { 0 }, StructSemantics(program.Vertex.Hlsl, "Varyings"));
        Assert.Equal(new uint[] { 0 }, StructSemantics(program.Fragment.Hlsl, "Varyings"));
    }

    internal static void AssertHlslStageLinkage(GpuShaderStageCode vertex, GpuShaderStageCode pixel)
    {
        var outputs = HlslSemantics(vertex.Hlsl, EntrySignature(vertex).Groups["output"].Value);
        Match entry = EntrySignature(pixel);
        string inputType = entry.Groups["input"].Value;
        (string Type, string Semantic)[] inputs = entry.Groups["semantic"] is { Success: true } semantic
            ? [(inputType, semantic.Value.ToUpperInvariant())]
            : HlslSemantics(pixel.Hlsl, inputType).ToArray();
        Assert.NotEmpty(inputs);
        var texcoords = inputs.Where(field => field.Semantic.StartsWith("TEXCOORD", StringComparison.Ordinal))
            .Select(field => field.Semantic).ToArray();
        Assert.Equal(Enumerable.Range(0, texcoords.Length).Select(index => $"TEXCOORD{index}"), texcoords);
        Assert.Equal(outputs.Take(inputs.Length), inputs);
    }

    static void AssertRawStorageView(GpuShaderProgram program, GpuShaderBinding binding)
    {
        string name = Regex.Escape(binding.Name);
        Assert.Matches($@"ByteAddressBuffer\s+{name}(?:_\d+)?\s*:\s*register\(t{binding.HlslRegister}\);",
            program.Vertex.Hlsl + "\n" + program.Fragment.Hlsl);
    }

    static uint[] StructSemantics(string hlsl, string structName)
    {
        int start = hlsl.IndexOf("struct " + structName, StringComparison.Ordinal);
        if (start < 0) return Array.Empty<uint>();
        int open = hlsl.IndexOf('{', start);
        int close = open < 0 ? -1 : hlsl.IndexOf('}', open);
        if (close < 0) return Array.Empty<uint>();

        return Regex.Matches(hlsl.Substring(open, close - open), @":\s*TEXCOORD(\d+)\s*;")
            .Select(m => uint.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
            .OrderBy(i => i)
            .ToArray();
    }

    static IEnumerable<(string Type, string Semantic)> HlslSemantics(string hlsl, string structure)
        => HlslVaryings(hlsl, structure).Select(field => (field.Type, field.Semantic));

    static IEnumerable<(string Type, string Semantic, bool Flat)> HlslVaryings(string hlsl, string structure)
        => Regex.Matches(ReadHlslStruct(hlsl, structure).Groups["members"].Value,
                @"\b(?:(?<flat>nointerpolation)\s+)?(?<type>\w+)\s+\w+\s*:\s*(?<semantic>\w+)\s*;")
            .Select(field => (field.Groups["type"].Value, field.Groups["semantic"].Value.ToUpperInvariant(),
                field.Groups["flat"].Success));

    static Match ReadHlslStruct(string hlsl, string structure)
    {
        var declaration = Regex.Match(hlsl, $@"\bstruct\s+{Regex.Escape(structure)}\s*\{{(?<members>[^}}]*)\}}");
        Assert.True(declaration.Success);
        return declaration;
    }

    static Match EntrySignature(GpuShaderStageCode stage)
    {
        var entry = Regex.Match(stage.Hlsl,
            $@"\b(?<output>\w+)\s+{Regex.Escape(stage.EntryPoint)}\(\s*(?<input>\w+)\s+\w+(?:\s*:\s*(?<semantic>\w+))?[^)]*\)");
        Assert.True(entry.Success);
        return entry;
    }

    static IEnumerable<uint> ShadowVertexSemantics(string id) => Locations(id switch
    {
        "shadow.point-clear" => 0,
        _ when id.StartsWith("foliage.", StringComparison.Ordinal) => 11,
        _ when id.Contains("-skinned", StringComparison.Ordinal) => 7,
        "shadow.cascade" or "shadow.point" => 12,
        _ => 15,
    });

    static IEnumerable<uint> ShadowFragmentSemantics(string id) => Locations(id switch
    {
        "foliage.cascade-cutout" or "foliage.prepared-cascade-cutout" => 3,
        _ when id.Contains("-cutout", StringComparison.Ordinal) => 7,
        _ when id.Contains("-skinned-dissolve", StringComparison.Ordinal) => 4,
        _ when id.Contains("-dissolve", StringComparison.Ordinal) => 5,
        _ => 1,
    });

    static IEnumerable<uint> Locations(int count) => Enumerable.Range(0, count).Select(value => (uint)value);
}
