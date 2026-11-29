using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class D3D11FxcValidationTests
{
    [Theory]
    [InlineData("litPacking.readback")]
    [InlineData("model.rigid")]
    [InlineData("model.skinned")]
    public void BundledLitProgramSurvivesFxc(string id)
    {
        var program = GpuShaderBundle.FromAssembly(typeof(D3D11FxcValidationTests).Assembly).Get(id);
        if (!OperatingSystem.IsWindows()) return;

        var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        Assert.NotEmpty(compiled.VertexDxbc);
        Assert.NotEmpty(compiled.FragmentDxbc);
    }
}
