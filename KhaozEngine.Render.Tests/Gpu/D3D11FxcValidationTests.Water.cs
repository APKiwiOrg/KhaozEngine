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
    public void BundledWaterProgramSurvivesFxc(string id)
    {
        var program = Render3DShaderBundle.Get(id);
        if (!OperatingSystem.IsWindows()) return;

        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        Assert.NotEmpty(compiled.VertexDxbc);
        Assert.NotEmpty(compiled.FragmentDxbc);
        uint[] locations = id == "water.clipmap" ? [0, 1, 2, 3] : [0];
        Assert.Equal(locations, D3D11Fxc.ReflectVertexInputs(compiled.VertexDxbc, id)
            .Where(input => input.Name == "TEXCOORD").Select(input => input.Index));
    }
}
