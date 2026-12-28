using System;
using System.IO;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class GoldenBakeRendererScopeTests : IDisposable
{
    const int Width = 64;
    const int Height = 36;
    const string Backend = "testbackend";

    readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("ke-bake-renderer-");
    readonly string? _renderer = Environment.GetEnvironmentVariable("KE_RENDERER");
    readonly string? _updateGoldens = Environment.GetEnvironmentVariable("KE_UPDATE_GOLDENS");

    public GoldenBakeRendererScopeTests()
    {
        Environment.SetEnvironmentVariable("KE_RENDERER", "native");
        Environment.SetEnvironmentVariable("KE_UPDATE_GOLDENS", "1");
    }

    [GpuFact]
    public void TwoDimensionalCaptureCanBakeWithNative3DSelected()
    {
        byte[] rgba = Render2DSnapshot.Capture(Width, Height, new Color(.2f, .4f, .6f, 1f), _ => { });
        BakeAndAssertWritten("scene2d", rgba);
    }

    [GpuFact]
    public void ExplicitManagedSceneCanBakeWithNative3DSelected()
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        IGpuDevice device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            Width, Height, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Managed);
        using var commands = device.Factory.CreateCommandList();

        scene.Begin();
        scene.PrepareFrame(Width, Height);
        using (GpuRecording.Open(device, commands, nameof(ExplicitManagedSceneCanBakeWithNative3DSelected)))
            scene.RenderInternal(commands, Width, Height, target);
        device.Submit(commands);
        byte[] rgba = GpuReadback.ToRgba(device, texture, Width, Height);
        RendererSelection.RequireManagedForGoldenBake(Assert.IsType<RendererKind>(scene.LastFrameRenderer));

        BakeAndAssertWritten("scene3d", rgba);
    }

    [GpuFact]
    public void ACaptureWithNoRendererNamedCannotBakeOnANativeDevice()
    {
        Environment.SetEnvironmentVariable("KE_RENDERER", null);
        using var gpu = GpuDeviceContext.CreateHeadless();

        Exception? failure = Record.Exception(() => Render3DSnapshot.Capture(1, 1, _ => { }, _ => { }));

        Assert.Equal(gpu.GpuDevice is INativeGpuToken,
            failure is NativeRendererException { Reason: NativeRendererRefusal.GoldenBakeRequiresManaged });
    }

    void BakeAndAssertWritten(string name, byte[] rgba)
    {
        GoldenCompare.AssertOrUpdate(name, rgba, Width, Height,
            _scratch.FullName, _scratch.FullName, Backend, updateGoldens: true);

        Assert.True(File.Exists(Path.Combine(_scratch.FullName, $"{name}.{Backend}.txt")));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("KE_RENDERER", _renderer);
        Environment.SetEnvironmentVariable("KE_UPDATE_GOLDENS", _updateGoldens);
        _scratch.Delete(recursive: true);
    }
}
