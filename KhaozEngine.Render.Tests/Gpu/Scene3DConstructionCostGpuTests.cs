using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.TestKit;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class Scene3DConstructionCostGpuTests
{
    const string ModelProgram = "model.rigid";

    [MetalCandidateTheory]
    [InlineData(RendererKind.Managed)]
    [InlineData(RendererKind.Native)]
    [SupportedOSPlatform("macos")]
    public void A_second_scene_on_the_same_Metal_device_compiles_no_library(RendererKind renderer)
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        using var fresh = new CppMetalProvider().CreateHeadless().Device;

        var first = CompiledSources(device);
        Assert.NotEmpty(first);
        Assert.Empty(CompiledSources(device));
        Assert.Equal(first, CompiledSources(fresh));

        string[] CompiledSources(IGpuDevice device) => MetalLibraryCompileObservation.Capture(device, () =>
            {
                if (renderer == RendererKind.Native) DrawNativeFrame(device);
                else BuildScene(device);
            })
            .Select(compile => compile.Source).Order(StringComparer.Ordinal).ToArray();
    }

    [GpuFact]
    public void A_second_scene_on_the_same_device_reuses_compiled_shader_inputs()
    {
        using var devices = new ConstructionDevices();
        using var gpu = devices.Create();
        var first = BuildScene(gpu.GpuDevice);
        var second = BuildScene(gpu.GpuDevice);

        Assert.Equal(first.Programs, second.Programs);
        if (first.Shaders is D3D11ShaderSet) AssertReusedDxbc(first, second);
    }

    [GpuFact]
    public void A_fresh_device_reuses_bundled_programs_with_its_own_pipelines()
    {
        using var devices = new ConstructionDevices();
        Construction first;
        using (var firstGpu = devices.Create())
            first = BuildScene(firstGpu.GpuDevice);
        using var secondGpu = devices.Create();
        var second = BuildScene(secondGpu.GpuDevice);

        Assert.Equal(first.Programs, second.Programs);
        Assert.NotSame(first.Shaders, second.Shaders);
        Assert.NotSame(first.Pipeline, second.Pipeline);
        if (first.Shaders is D3D11ShaderSet) AssertReusedDxbc(first, second);
    }

    // The native renderer compiles what a frame draws with, so its scene has to draw one.
    static void DrawNativeFrame(IGpuDevice gpu)
    {
        const int Size = 64;
        using var target = gpu.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            Size, Size, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var framebuffer = gpu.Factory.CreateFramebuffer(null, target);
        using var commands = gpu.Factory.CreateCommandList();
        using var scene = new Scene3D(gpu, framebuffer.Outputs, renderer: RendererKind.Native);
        var stage = new FrontStage(Size, Size, 4.5f);
        stage.Setup(scene, AntiAliasing.Off);
        scene.Begin();
        stage.Wall(scene);
        scene.PrepareFrame(Size, Size);
        using (GpuRecording.Open(gpu, commands, nameof(DrawNativeFrame)))
            scene.RenderInternal(commands, Size, Size, framebuffer);
        gpu.Submit(commands);
        gpu.WaitForIdle();
        Assert.Equal(RendererKind.Native, scene.LastFrameRenderer);
    }

    static Construction BuildScene(IGpuDevice gpu)
    {
        using var target = gpu.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            64, 64, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var framebuffer = gpu.Factory.CreateFramebuffer(null, target);
        var device = new CoverageRecessionObservedDevice(gpu);
        var trace = new CompiledSceneShaderTrace(gpu.Backend);
        var diagnostics = new D3D11ShaderCompileDiagnostics();
        Construction? result = null;
        using (diagnostics.Use())
        {
            trace.Run(() =>
            {
                using var scene = new Scene3D(device, framebuffer.Outputs, renderer: RendererKind.Managed);
                var pipeline = Assert.Single(device.Pipelines, entry =>
                    device.CompiledGraphics.TryGetValue(entry.Value.ShaderSet, out var program)
                    && program.Id == ModelProgram && program.Variant.Length == 0);
                IGpuShaderSet shaders = pipeline.Value.ShaderSet;
                shaders.EnsureCompilationReady();
                result = new([.. device.CompiledGraphics.Values, .. device.CompiledCompute.Values], shaders, pipeline.Key,
                    diagnostics.GetRecords());
            });
        }
        return Assert.IsType<Construction>(result);
    }

    static void AssertReusedDxbc(Construction first, Construction second)
    {
        AssertReusedStage(GpuShaderStages.Vertex, "vertex");
        AssertReusedStage(GpuShaderStages.Fragment, "fragment");

        void AssertReusedStage(GpuShaderStages stage, string label)
        {
            var warm = Assert.Single(second.Dxbc, record => record.Stage == stage
                && (record.Program == ModelProgram || record.Program == $"{ModelProgram} [{label}]"));
            Assert.True(warm.CacheHit);
            Assert.Contains(first.Dxbc, record => record.Stage == stage && record.SourceKey == warm.SourceKey && !record.CacheHit);
        }
    }

    // Both C++ backends keep compiled code by its bytes, so a scene that asks for the same program objects compiles nothing.
    sealed record Construction(object[] Programs, IGpuShaderSet Shaders, IGpuPipeline Pipeline,
        D3D11ShaderCompileRecord[] Dxbc);

    sealed class ConstructionDevices : IDisposable
    {
        DirectoryInfo? cacheDirectory;

        internal GpuDeviceContext Create()
        {
            var selection = GpuBackendSelector.Resolve();
            if (selection.Backend != GpuBackendKind.Direct3D11Native) return GpuDeviceContext.CreateHeadless(selection);

            cacheDirectory ??= Directory.CreateTempSubdirectory("ke-scene-dxbc-");
            var settings = (D3D11HeadlessDiagnosticSettings)GpuDeviceContext.ResolveHeadlessDiagnosticSettings(
                selection.Backend, new(false, false));
            var attempt = GpuDeviceContext.CreateHeadlessAttempt(selection.Backend, settings with { ShaderCache = cacheDirectory.FullName });
            return attempt.Context ?? throw new GpuDiagnosticFailureException(attempt.Failures);
        }

        public void Dispose() => cacheDirectory?.Delete(recursive: true);
    }
}
