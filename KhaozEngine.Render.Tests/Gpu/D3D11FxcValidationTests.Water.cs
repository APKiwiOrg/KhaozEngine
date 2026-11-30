using System;
using System.Linq;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class D3D11FxcValidationTests
{
    [Theory]
    [InlineData("water.surface", 1)]
    [InlineData("water.clipmap", 4)]
    [InlineData("water.caustic-field", 0)]
    [InlineData("water.caustic-subtract", 0)]
    [InlineData("water.caustic-sheet", 1)]
    public void BundledWaterProgramSurvivesFxc(string id, int inputCount)
    {
        var program = Render3DShaderBundle.Get(id);
        if (!OperatingSystem.IsWindows()) return;

        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        Assert.NotEmpty(compiled.VertexDxbc);
        Assert.NotEmpty(compiled.FragmentDxbc);
        var locations = Enumerable.Range(0, inputCount).Select(location => (uint)location);
        Assert.Equal(locations, D3D11Fxc.ReflectVertexInputs(compiled.VertexDxbc, id)
            .Where(input => input.Name == "TEXCOORD").Select(input => input.Index));
    }
}
