using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.TestKit;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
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

    [SceneShaderReuseControlGpuFact]
    public void A_second_scene_on_the_same_device_reuses_compiled_shader_inputs()
    {
        using var devices = new ConstructionDevices();
        using var gpu = devices.Create();
        var first = BuildScene(gpu.GpuDevice);
        var second = BuildScene(gpu.GpuDevice);

        Assert.Same(first.Program, second.Program);
        switch (first.Shaders)
        {
            case VulkanShaderSet vulkan:
                var nextVulkan = Assert.IsType<VulkanShaderSet>(second.Shaders);
                Assert.NotEqual(0UL, vulkan.VertexModule);
                Assert.NotEqual(0UL, vulkan.FragmentModule);
                Assert.Equal(vulkan.VertexModule, nextVulkan.VertexModule);
                Assert.Equal(vulkan.FragmentModule, nextVulkan.FragmentModule);
                break;
            case MetalShaderSet metal:
                Assert.Same(metal.Table, Assert.IsType<MetalShaderSet>(second.Shaders).Table);
                break;
            case D3D11ShaderSet:
                AssertReusedDxbc(first, second);
                break;
        }
    }

    [SceneShaderReuseControlGpuFact]
    public void A_fresh_device_reuses_bundled_programs_with_its_own_pipelines()
    {
        using var devices = new ConstructionDevices();
        Construction first;
        using (var firstGpu = devices.Create())
            first = BuildScene(firstGpu.GpuDevice);
        using var secondGpu = devices.Create();
        var second = BuildScene(secondGpu.GpuDevice);

        Assert.Same(first.Program, second.Program);
        Assert.NotSame(first.Shaders, second.Shaders);
        Assert.NotSame(first.Pipeline, second.Pipeline);
        if (first.Shaders is MetalShaderSet metal)
            Assert.NotSame(metal.Table, Assert.IsType<MetalShaderSet>(second.Shaders).Table);
        if (first.Shaders is D3D11ShaderSet)
            AssertReusedDxbc(first, second);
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
                using var scene = new Scene3D(device, framebuffer.Outputs, null);
                var pipeline = Assert.Single(device.Pipelines, entry =>
                    device.CompiledGraphics.TryGetValue(entry.Value.ShaderSet, out var program)
                    && program.Id == ModelProgram && program.Variant.Length == 0);
                IGpuShaderSet shaders = pipeline.Value.ShaderSet;
                shaders.EnsureCompilationReady();
                result = new(device.CompiledGraphics[shaders], shaders, pipeline.Key, diagnostics.GetRecords());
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

    sealed record Construction(GpuShaderProgram Program, IGpuShaderSet Shaders, IGpuPipeline Pipeline,
        D3D11ShaderCompileRecord[] Dxbc);

    sealed class ConstructionDevices : IDisposable
    {
        DirectoryInfo? cacheDirectory;

        internal GpuDeviceContext Create()
        {
            var selection = GpuBackendSelector.Resolve();
            if (selection.Backend != GpuBackendKind.Direct3D11Native)
            {
                using var control = new BackendProviderScope(selection.Backend, selection.Backend == GpuBackendKind.MetalNative
                    ? KhaozEngineMetal.CreateControl()
                    : KhaozEngineVulkan.CreateControl());
                return GpuDeviceContext.CreateHeadless(selection);
            }

            cacheDirectory ??= Directory.CreateTempSubdirectory("ke-scene-dxbc-");
            var settings = (D3D11HeadlessDiagnosticSettings)GpuDeviceContext.ResolveHeadlessDiagnosticSettings(
                selection.Backend, new(false, false));
            var attempt = GpuDeviceContext.CreateHeadlessAttempt(selection.Backend, settings with { ShaderCache = cacheDirectory.FullName });
            return attempt.Context ?? throw new GpuDiagnosticFailureException(attempt.Failures);
        }

        public void Dispose() => cacheDirectory?.Delete(recursive: true);
    }
}

public sealed class SceneShaderReuseControlGpuFactAttribute : FactAttribute
{
    public SceneShaderReuseControlGpuFactAttribute()
    {
        Skip = GpuTestGate.SkipReason();
        if (Skip is not null) return;

        string? pinned = GpuBackendSelector.Resolve().Backend switch
        {
            GpuBackendKind.VulkanNative => VulkanTestProvider.ExplicitMode,
            GpuBackendKind.MetalNative => MetalTestProvider.ExplicitMode,
            _ => null,
        };
        if (pinned == "candidate") Skip = "Scene shader reuse checks require the control provider's shader cache evidence.";
    }
}
