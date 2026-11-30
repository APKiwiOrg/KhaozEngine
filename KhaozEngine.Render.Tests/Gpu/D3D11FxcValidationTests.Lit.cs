using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class D3D11FxcValidationTests
{
    public static TheoryData<string, string> LitProgramKeys
    {
        get
        {
            var keys = new TheoryData<string, string> { { "litPacking.readback", "" } };
            var bundle = GpuShaderBundle.FromAssembly(typeof(Render3DShaderBundle).Assembly);
            foreach (var program in bundle.Programs.Where(program =>
                         program.Id.StartsWith("model.", StringComparison.Ordinal)
                         || program.Id.StartsWith("shadow.", StringComparison.Ordinal)))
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
        if (id.StartsWith("shadow.", StringComparison.Ordinal))
        {
            Assert.Equal(ShadowVertexSemantics(id), D3D11Fxc.ReflectVertexInputs(compiled.VertexDxbc, id)
                .Where(input => string.Equals(input.Name, "TEXCOORD", StringComparison.OrdinalIgnoreCase))
                .Select(input => input.Index));
            if (id != "shadow.point-clear")
                Assert.Equal(ShadowFragmentSemantics(id), D3D11Fxc.ReflectVertexInputs(compiled.FragmentDxbc, id)
                    .Where(input => string.Equals(input.Name, "TEXCOORD", StringComparison.OrdinalIgnoreCase))
                    .Select(input => input.Index));
        }
    }

    [Theory, MemberData(nameof(LitProgramKeys))]
    public void BundledLitProgramUsesRawViewsForD3D11Storage(string id, string variant)
    {
        var program = LitProgram(id, variant);
        var policy = D3D11ViewPolicy.ForBuffer(GpuBufferUsage.StructuredBufferReadOnly);
        Assert.True(policy.RawViews);
        Assert.True(policy.ShaderResource);
        string hlsl = program.Vertex.Hlsl + "\n" + program.Fragment.Hlsl;
        foreach (var binding in program.Bindings.Where(binding => binding.Kind == GpuResourceKind.StructuredBufferReadOnly))
        {
            string name = System.Text.RegularExpressions.Regex.Escape(binding.Name);
            Assert.Matches($@"ByteAddressBuffer\s+{name}(?:_\d+)?\s*:\s*register\(t{binding.HlslRegister}\);", hlsl);
        }
        Assert.DoesNotContain("StructuredBuffer<", hlsl, StringComparison.Ordinal);
    }

    public static TheoryData<string> ShadowProgramIds => new(VulkanShaderBindingTableTests.ShadowPrograms.Select(row => row.Id));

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

        Assert.Equal(ShadowVertexSemantics(id), Semantics(program.Vertex.Hlsl, EntryInput(program.Vertex)));
        Assert.Equal(ShadowFragmentSemantics(id), Semantics(program.Fragment.Hlsl, EntryInput(program.Fragment)));
    }

    static string EntryInput(GpuShaderStageCode stage)
    {
        Match entry = Regex.Match(stage.Hlsl, $@"\b{Regex.Escape(stage.EntryPoint)}\(\s*(\w+)\s+\w+");
        Assert.True(entry.Success);
        return entry.Groups[1].Value;
    }

    static IEnumerable<uint> ShadowVertexSemantics(string id) => Locations(id switch
    {
        "shadow.point-clear" => 0,
        _ when id.Contains("-skinned", StringComparison.Ordinal) => 7,
        "shadow.cascade" or "shadow.point" => 12,
        _ => 15,
    });

    static IEnumerable<uint> ShadowFragmentSemantics(string id) => Locations(id switch
    {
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
