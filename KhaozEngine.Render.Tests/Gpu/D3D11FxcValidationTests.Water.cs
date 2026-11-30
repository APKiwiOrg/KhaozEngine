using System;
using System.Linq;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class D3D11FxcValidationTests
{
    [Theory]
    [InlineData("water.surface")]
    [InlineData("water.clipmap")]
    [InlineData("water.triangle")]
    [InlineData("water.clipmap-triangle")]
    [InlineData("water.bounded")]
    public void BundledWaterProgramSurvivesFxc(string id)
    {
        var program = Render3DShaderBundle.Get(id);
        if (!OperatingSystem.IsWindows()) return;

        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        Assert.NotEmpty(compiled.VertexDxbc);
        Assert.NotEmpty(compiled.FragmentDxbc);
        uint[] locations = id is "water.clipmap" or "water.clipmap-triangle" ? [0, 1, 2, 3] : [0];
        Assert.Equal(locations, D3D11Fxc.ReflectVertexInputs(compiled.VertexDxbc, id)
            .Where(input => input.Name == "TEXCOORD").Select(input => input.Index));
        if (id is "water.triangle" or "water.clipmap-triangle")
            BundledWaterOpticsEmissionTests.VerifyOptimizedDxbcQuotient(Disassemble(compiled.FragmentDxbc));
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
}
