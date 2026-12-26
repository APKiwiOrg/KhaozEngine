using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererWindowFormatTests(ITestOutputHelper output)
{
    const int Width = 144, Height = 96;

    [NativeRendererCandidateTheory]
    [InlineData("hdr_bloom")]
    [InlineData("ldr_msaa")]
    [InlineData("upscaled")]
    [InlineData("split")]
    [InlineData("fused")]
    public void ABgraTargetMatchesManagedPixels(string route)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var vulkan = gpu.GpuDevice as CppGpuDevice;
        if (vulkan is not null) Assert.True(vulkan.ValidationState.Armed);
        bool resolves = route is "split" or "fused", shadowed = false;

        PairedRendererParity.Run(gpu.GpuDevice, "window_format_" + route, Width, Height, scene =>
        {
            NativeRendererResolveTests.Resolving(scene, resolves ? TemporalUpscale.Quality : TemporalUpscale.Native);
            var post = scene.Post;
            post.Hdr.Enabled = route != "ldr_msaa";
            post.Bloom.Enabled = route == "hdr_bloom";
            post.Bloom.Threshold = .5f;
            post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
            post.LightDirection = new(.6f, -.5f, -.3f);
            if (!resolves)
                post.Quality.AntiAliasing = route == "ldr_msaa" ? AntiAliasing.Msaa(4) : AntiAliasing.Off;
            if (route == "upscaled")
                (post.RenderScale, post.RenderWidth, post.RenderHeight) = (RenderScale.FixedInternal, Width / 2, Height / 2);
            if (resolves)
                scene.TemporalResolveEntryForTests = route == "fused" ? TemporalResolveEntry.Fused : TemporalResolveEntry.Split;
            return NativeRendererResolveTests.Stage(scene);
        }, output, compareGolden: false, frames: 3, compareEveryFrame: true, format: GpuPixelFormat.B8G8R8A8UNorm,
            shadows: new ShadowSettings
            {
                Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256, ShadowCascadeCount = 2, ShadowMaxDistance = 40f,
            }, verifyFrame: scene =>
            {
                shadowed |= scene.LastShadowPassDiagnostics.RigidDrawCalls > 0;
                Assert.Equal(route == "ldr_msaa" ? 4 : 1, scene.RenderTargetSampleCount);
                Assert.Equal(route is "upscaled" or "split" or "fused", scene.CurrentFrameView.Width < Width);
            });

        Assert.True(shadowed);
        if (vulkan is not null) Assert.Equal(0u, vulkan.ValidationState.Errors);
    }
}
