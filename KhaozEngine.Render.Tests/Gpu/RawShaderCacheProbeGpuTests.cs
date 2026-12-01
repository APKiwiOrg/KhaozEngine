using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

[Collection("SpirvCompileCacheSerial")]
public sealed class RawShaderCacheProbeGpuTests(ITestOutputHelper output)
{
    const string VertexGlsl = "#version 450\nvoid main() { gl_Position = vec4(0.0, 0.0, 0.0, 1.0); }";
    const string FragmentGlsl = "#version 450\nlayout(location=0) out vec4 color; void main() { color = vec4(1.0); }";

    [GpuFact]
    [Trait("Category", "Diagnostic")]
    public void Repeated_raw_shader_requests_report_glsl_compiles()
    {
        using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
        IGpuResourceFactory factory = gpu.GpuDevice.Factory;
        long initial = SpirvCompileCache.Shared.CompileCount;
        using IGpuShaderSet first = factory.CreateShadersFromSpirv(VertexGlsl, FragmentGlsl);
        long afterFirst = SpirvCompileCache.Shared.CompileCount;
        using IGpuShaderSet second = factory.CreateShadersFromSpirv(VertexGlsl, FragmentGlsl);
        long afterSecond = SpirvCompileCache.Shared.CompileCount;
        output.WriteLine($"Initial raw shader GLSL compiles: {afterFirst - initial}. Second raw shader GLSL compiles: {afterSecond - afterFirst}.");
    }
}
