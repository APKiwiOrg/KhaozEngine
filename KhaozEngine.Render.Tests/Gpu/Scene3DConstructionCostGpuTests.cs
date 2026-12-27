using System;
using System.Linq;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.TestKit;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class Scene3DConstructionCostGpuTests
{
    const string ModelProgram = "model.rigid";

    [MetalCandidateFact]
    [SupportedOSPlatform("macos")]
    public void A_second_scene_on_the_same_Metal_device_compiles_no_library()
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        using var fresh = new CppMetalProvider().CreateHeadless().Device;

        var first = CompiledSources(device);
        Assert.NotEmpty(first);
        Assert.Empty(CompiledSources(device));
        Assert.Equal(first, CompiledSources(fresh));

        static string[] CompiledSources(IGpuDevice device) => MetalLibraryCompileObservation.Capture(device, () => BuildScene(device))
            .Select(compile => compile.Source).Order(StringComparer.Ordinal).ToArray();
    }

    [GpuFact]
    public void A_second_scene_on_the_same_device_reuses_compiled_shader_inputs()
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        var first = BuildScene(gpu.GpuDevice);
        var second = BuildScene(gpu.GpuDevice);

        Assert.Equal(first.Programs, second.Programs);
    }

    [GpuFact]
    public void A_fresh_device_reuses_bundled_programs_with_its_own_pipelines()
    {
        Construction first;
        using (var firstGpu = GpuDeviceContext.CreateHeadless())
            first = BuildScene(firstGpu.GpuDevice);
        using var secondGpu = GpuDeviceContext.CreateHeadless();
        var second = BuildScene(secondGpu.GpuDevice);

        Assert.Equal(first.Programs, second.Programs);
        Assert.NotSame(first.Shaders, second.Shaders);
        Assert.NotSame(first.Pipeline, second.Pipeline);
    }

    static Construction BuildScene(IGpuDevice gpu)
    {
        using var target = gpu.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            64, 64, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var framebuffer = gpu.Factory.CreateFramebuffer(null, target);
        var device = new CoverageRecessionObservedDevice(gpu);
        var trace = new CompiledSceneShaderTrace(gpu.Backend);
        Construction? result = null;
        trace.Run(() =>
        {
            using var scene = new Scene3D(device, framebuffer.Outputs, null);
            var pipeline = Assert.Single(device.Pipelines, entry =>
                device.CompiledGraphics.TryGetValue(entry.Value.ShaderSet, out var program)
                && program.Id == ModelProgram && program.Variant.Length == 0);
            IGpuShaderSet shaders = pipeline.Value.ShaderSet;
            shaders.EnsureCompilationReady();
            result = new([.. device.CompiledGraphics.Values, .. device.CompiledCompute.Values], shaders, pipeline.Key);
        });
        return Assert.IsType<Construction>(result);
    }

    // Both C++ backends keep compiled code by its bytes, so a scene that asks for the same program objects compiles nothing.
    sealed record Construction(object[] Programs, IGpuShaderSet Shaders, IGpuPipeline Pipeline);
}
