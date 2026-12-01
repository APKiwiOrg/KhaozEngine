using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Requires zero GLSL source compiles when constructing scenes on shared and fresh devices.</summary>
[Collection("SpirvCompileCacheSerial")]
public sealed class Scene3DConstructionCostGpuTests(ITestOutputHelper output)
{
    const uint W = 64, H = 64;

    [GpuFact]
    public void A_second_scene_on_the_same_device_compiles_nothing_new()
    {
        using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
        IGpuDevice gd = gpu.GpuDevice;
        using IGpuTexture target = gd.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            W, H, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using IGpuFramebuffer framebuffer = gd.Factory.CreateFramebuffer(null, target);

        long initial = SpirvCompileCache.Shared.CompileCount;
        using (var first = new Scene3D(gd, framebuffer.Outputs, null)) { }

        long afterFirst = SpirvCompileCache.Shared.CompileCount;
        using (var second = new Scene3D(gd, framebuffer.Outputs, null)) { }

        AssertNoGlslCompiles(initial, afterFirst);
    }

    [GpuFact]
    public void A_scene_on_a_FRESH_device_compiles_nothing_new_either()
    {
        long initial = SpirvCompileCache.Shared.CompileCount;
        BuildSceneOnFreshDevice();

        long afterFirst = SpirvCompileCache.Shared.CompileCount;
        BuildSceneOnFreshDevice();

        AssertNoGlslCompiles(initial, afterFirst);
    }

    void AssertNoGlslCompiles(long initial, long afterFirst)
    {
        long firstCompiles = afterFirst - initial;
        long secondCompiles = SpirvCompileCache.Shared.CompileCount - afterFirst;
        output.WriteLine($"Initial scene GLSL compiles: {firstCompiles}. Second scene GLSL compiles: {secondCompiles}.");
        Assert.Equal(0L, firstCompiles);
        Assert.Equal(0L, secondCompiles);
    }

    static void BuildSceneOnFreshDevice()
    {
        using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
        IGpuDevice gd = gpu.GpuDevice;
        using IGpuTexture target = gd.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            W, H, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using IGpuFramebuffer framebuffer = gd.Factory.CreateFramebuffer(null, target);
        using var scene = new Scene3D(gd, framebuffer.Outputs, null);
    }
}
