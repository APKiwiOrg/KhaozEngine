using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class MotionShaderSignatureTests
{
    public static TheoryData<string, string> MotionPrograms()
    {
        var data = new TheoryData<string, string>();
        var bundle = GpuShaderBundle.FromAssembly(typeof(Render3DShaderBundle).Assembly);
        foreach (GpuShaderProgram program in bundle.Programs)
            if (program.Id.EndsWith("-motion", StringComparison.Ordinal)) data.Add(program.Id, program.Variant);
        return data;
    }

    [Theory, MemberData(nameof(MotionPrograms))]
    public void TheFragmentReadsAGapFreeBlockItsVertexEmitsAtTheSameIndices(string id, string variant)
    {
        var program = Render3DShaderBundle.Get(id, variant);
        D3D11FxcValidationTests.AssertHlslStageLinkage(program.Vertex, program.Fragment);
    }

    [Theory, MemberData(nameof(MotionPrograms))]
    public void EveryVariantWritesTheFourthOutput(string id, string variant)
    {
        var fragment = Render3DShaderBundle.Get(id, variant).Fragment;
        var packing = new LitModelPackingTests.SpirvPacking(fragment.Spirv.Span);
        Assert.Contains((3u, GpuVertexElementFormat.Float4), packing.FragmentOutputs());
    }
}
