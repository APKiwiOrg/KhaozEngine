using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class ShaderNativeResultRefusalTests
{
    [Fact]
    public void FxcOutputAndVertexReflectionRejectEmptyModulesBeforeInterop()
    {
        D3D11ShaderResultValidation.RequireFxcOutput(1, "cs_5_0", "output");
        var output = Assert.Throws<ShaderValidationException>(
            () => D3D11ShaderResultValidation.RequireFxcOutput(0, "cs_5_0", "output"));
        Assert.Equal(ShaderValidationRefusal.D3D11FxcOutputEmpty, output.Reason);
        Assert.Equal("output", output.Label);
        Assert.Equal(GpuShaderStages.Compute, output.Stage);
        Assert.Equal("cs_5_0", output.Profile);

        D3D11ShaderResultValidation.RequireVertexModule(1, "vertex");
        var vertex = Assert.Throws<ShaderValidationException>(
            () => D3D11ShaderResultValidation.RequireVertexModule(0, "vertex"));
        Assert.Equal(ShaderValidationRefusal.D3D11VertexModuleEmpty, vertex.Reason);
        Assert.Equal("vertex", vertex.Label);
    }

    [Fact]
    public void VertexReflectionKeepsTheActualNativeFailure()
    {
        var native = new InvalidOperationException("native reflection failure");
        var error = Assert.Throws<ShaderValidationException>(
            () => D3D11ShaderResultValidation.ThrowVertexReflectionFailure(native, "vertex"));
        Assert.Equal(ShaderValidationRefusal.D3D11VertexReflectionFailed, error.Reason);
        Assert.Equal("vertex", error.Label);
        Assert.Same(native, error.InnerException);
        Assert.Equal("native reflection failure", error.Diagnostic);
    }
}
