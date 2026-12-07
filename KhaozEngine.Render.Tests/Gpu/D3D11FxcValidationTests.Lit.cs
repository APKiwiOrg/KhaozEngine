using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Render3D.Internal;
using Vortice.D3DCompiler;
using Vortice.Direct3D11.Shader;
using Xunit;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class D3D11FxcValidationTests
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
        if (KhaozEngineD3D11.IsPlatformSupported) VerifyCoverageFxcLinkage(program);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    static void VerifyCoverageFxcLinkage(GpuShaderProgram program)
    {
        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        using var vertex = Compiler.Reflect<ID3D11ShaderReflection>(compiled.VertexDxbc);
        using var fragment = Compiler.Reflect<ID3D11ShaderReflection>(compiled.FragmentDxbc);
        Assert.Equal("SV_VERTEXID", Binding(Assert.Single(vertex.InputParameters)).Item1);
        var inputs = fragment.InputParameters.Select(parameter => (Binding(parameter), parameter.ComponentType)).ToArray();
        Assert.NotEmpty(inputs);
        Assert.Equal(vertex.OutputParameters.Take(inputs.Length).Select(parameter => (Binding(parameter), parameter.ComponentType)), inputs);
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
    public void BundledLitProgramSurvivesFxc(string id, string variant)
    {
        var program = LitProgram(id, variant);
        if (!OperatingSystem.IsWindows()) return;

        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        Assert.NotEmpty(compiled.VertexDxbc);
        Assert.NotEmpty(compiled.FragmentDxbc);
        if (id.StartsWith("foliage.", StringComparison.Ordinal))
            FoliageFxcInspection.Read(compiled).AssertLinkage(new FoliageFxcKey(id, variant));
    }

    [Theory, MemberData(nameof(LitProgramKeys))]
    public void BundledLitProgramUsesRawViewsForD3D11Storage(string id, string variant)
    {
        var program = LitProgram(id, variant);
        var policy = D3D11ViewPolicy.ForBuffer(GpuBufferUsage.StructuredBufferReadOnly);
        Assert.True(policy.RawViews);
        Assert.True(policy.ShaderResource);
        foreach (var binding in program.Bindings.Where(binding => binding.Kind == GpuResourceKind.StructuredBufferReadOnly))
            AssertRawStorageView(program, binding);
        Assert.DoesNotContain("StructuredBuffer<", program.Vertex.Hlsl + "\n" + program.Fragment.Hlsl, StringComparison.Ordinal);
    }

    static void AssertRawStorageView(GpuShaderProgram program, GpuShaderBinding binding)
    {
        string name = Regex.Escape(binding.Name);
        Assert.Matches($@"ByteAddressBuffer\s+{name}(?:_\d+)?\s*:\s*register\(t{binding.HlslRegister}\);",
            program.Vertex.Hlsl + "\n" + program.Fragment.Hlsl);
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

        if (OperatingSystem.IsWindows()) VerifyGroundFxcLinkage(program, count);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    static void VerifyGroundFxcLinkage(GpuShaderProgram program, int count)
    {
        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        using var vertex = Compiler.Reflect<ID3D11ShaderReflection>(compiled.VertexDxbc);
        using var fragment = Compiler.Reflect<ID3D11ShaderReflection>(compiled.FragmentDxbc);
        Assert.Equal(Locations(11), vertex.InputParameters.Select(Binding)
            .Where(input => input.Item1 == "TEXCOORD").Select(input => (uint)input.Item2));
        var inputs = fragment.InputParameters.Select(Binding).ToArray();
        Assert.Equal(Locations(count), inputs.Where(input => input.Item1 == "TEXCOORD").Select(input => (uint)input.Item2));
        Assert.Equal(vertex.OutputParameters.Select(Binding), inputs);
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

        Assert.Equal(ShadowVertexSemantics(id), Semantics(program.Vertex.Hlsl, EntrySignature(program.Vertex).Groups["input"].Value));
        Assert.Equal(ShadowFragmentSemantics(id), Semantics(program.Fragment.Hlsl, EntrySignature(program.Fragment).Groups["input"].Value));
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

    [Theory, MemberData(nameof(ShadowProgramIds))]
    public void BundledShadowProgramLinksFxcVaryingsAndRegisters(string id)
    {
        if (!OperatingSystem.IsWindows()) return;
        VerifyShadowFxcLinkage(id);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    static void VerifyShadowFxcLinkage(string id)
    {
        var program = Render3DShaderBundle.Get(id);
        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        using var vertex = Compiler.Reflect<ID3D11ShaderReflection>(compiled.VertexDxbc);
        using var pixel = Compiler.Reflect<ID3D11ShaderReflection>(compiled.FragmentDxbc);
        Assert.Equal(ShadowVertexSemantics(id), vertex.InputParameters.Select(Binding)
            .Where(input => input.Item1 == "TEXCOORD").Select(input => (uint)input.Item2));
        var pixelSignature = pixel.InputParameters.Select(Binding).ToArray();
        Assert.Equal(id == "shadow.point-clear" ? Locations(0) : ShadowFragmentSemantics(id),
            pixelSignature.Where(input => input.Item1 == "TEXCOORD").Select(input => (uint)input.Item2));
        Assert.Equal(vertex.OutputParameters.Select(Binding).Take(pixelSignature.Length), pixelSignature);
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

    static IEnumerable<(string Type, string Semantic)> HlslSemantics(string hlsl, string structure)
        => HlslVaryings(hlsl, structure).Select(field => (field.Type, field.Semantic));

    static IEnumerable<(string Type, string Semantic, bool Flat)> HlslVaryings(string hlsl, string structure)
    {
        Match declaration = ReadHlslStruct(hlsl, structure);
        return HlslFields(declaration.Groups["members"].Value, ";");
    }

    static IEnumerable<(string Type, string Semantic, bool Flat)> HlslFields(string declarations, string delimiter)
        => Regex.Matches(declarations,
                @"\b(?:(?<flat>nointerpolation)\s+)?(?<type>\w+)\s+\w+\s*:\s*(?<semantic>\w+)\s*" + delimiter)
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
            $@"\b(?<output>\w+)\s+{Regex.Escape(stage.EntryPoint)}\((?<parameters>\s*(?<input>\w+)\s+\w+(?:\s*:\s*(?<semantic>\w+))?[^)]*)\)");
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

    static GpuShaderProgram LitProgram(string id, string variant) => id == "litPacking.readback"
        ? GpuShaderBundle.FromAssembly(typeof(D3D11FxcValidationTests).Assembly).Get(id, variant)
        : Render3DShaderBundle.Get(id, variant);
}
