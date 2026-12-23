using System;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Metal.Internal.ObjC;
using KhaozEngine.Primitives;
using KhaozEngine.Probes.WindowSystem;
using KhaozEngine.Windowing;
using Silk.NET.Windowing;
using Silk.NET.Windowing.Glfw;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class MetalCandidateWindowFrameGpuTests
{
    [MetalWindowFixtureFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task PublicCandidateOpensABorrowedCocoaWindow()
        => Run("public-cocoa", Environment.GetEnvironmentVariable("KE_METAL_WINDOW_PRODUCT_LIBRARY"));

    [MetalWindowFixtureFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task AppWindowResizeForwardsTheFramebufferExtent() => Run("appwindow-resize");

    [SupportedOSPlatform("macos")]
    static void VerifyPublicCocoa()
    {
        GlfwWindowing.RegisterPlatform();
        using var silk = Window.Create(WindowOptions.Default with
        {
            API = GraphicsAPI.None,
            IsVisible = false,
            Size = new(64, 48),
        });
        silk.Initialize();
        nint cocoa = silk.Native?.Cocoa ?? throw new InvalidOperationException("No Cocoa window.");
        var pixels = silk.FramebufferSize;
        var request = new GpuWindowedDeviceRequest(new(GpuWindowKind.Cocoa, cocoa), (uint)pixels.X,
            (uint)pixels.Y, SyncToVerticalBlank: true);
        IGpuBackendProvider provider = new CppMetalProvider();
        using var device = Assert.IsType<CppMetalWindowDevice>(provider.CreateForWindow(in request).Device);
        var framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
        Assert.Equal((uint)pixels.X, framebuffer.Width);
        Assert.Equal((uint)pixels.Y, framebuffer.Height);
        Assert.False(new CAMetalLayer(new NSWindow(cocoa).ContentView().Layer()).IsNull);
    }

    [SupportedOSPlatform("macos")]
    static void VerifyAppWindowResize(MetalWindowFrameFixture host)
    {
        GpuBackendProviders.Register(GpuBackendKind.MetalNative, new CppMetalProvider());
        using var app = new AppWindow("Hidden Metal resize", 64, 48, PresentMode.Vsync, FrameCap.Auto,
            GpuBackendKind.MetalNative);
        var silk = app.SilkWindow;
        nint cocoa = silk.Native?.Cocoa ?? throw new InvalidOperationException("No Cocoa window.");
        Assert.Equal(("silk", "borrowed-handles"), (PlatformWindow.Host(app), PlatformWindow.Route(app)));
        Assert.Equal(new GpuWindowHandle(GpuWindowKind.Cocoa, cocoa), app.PresentationHandle);
        var device = Assert.IsType<CppMetalWindowDevice>(app.GpuDevice);
        var framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
        var layer = new CAMetalLayer(new NSWindow(cocoa).ContentView().Layer());
        var startup = silk.FramebufferSize;
        var before = device.ReadPresentation();
        Assert.Equal((uint)startup.X, framebuffer.Width);
        Assert.Equal((uint)startup.Y, framebuffer.Height);

        app.Resize(96, 72);
        app.ServiceWindow();
        device.Present();

        var pixels = silk.FramebufferSize;
        var after = device.ReadPresentation();
        Assert.Equal(96, app.WindowWidth);
        Assert.Equal(72, app.WindowHeight);
        Assert.NotEqual(startup, pixels);
        Assert.Equal((uint)pixels.X, framebuffer.Width);
        Assert.Equal((uint)pixels.Y, framebuffer.Height);
        Assert.Equal((double)pixels.X, layer.DrawableSize().Width);
        Assert.Equal((double)pixels.Y, layer.DrawableSize().Height);
        Assert.True(after.generation > before.generation);
        Assert.True(after.sequence > before.sequence);

        VerifyHiddenFrame(host, app);
    }

    [SupportedOSPlatform("macos")]
    static void VerifyHiddenFrame(MetalWindowFrameFixture host, AppWindow app)
    {
        var device = Assert.IsType<CppMetalWindowDevice>(app.GpuDevice);
        var framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
        Assert.Equal((uint)app.FramebufferWidth, framebuffer.Width);
        Assert.Equal((uint)app.FramebufferHeight, framebuffer.Height);
        uint pitch = (framebuffer.Width * 4 + 255) & ~255u;
        using var readback = device.Factory.CreateBuffer(new(pitch * framebuffer.Height, GpuBufferUsage.Staging));
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, new Color(1, 0, 0));
        host.CopyDrawable(device, commands, readback);
        commands.End();
        device.Submit(commands);
        device.Present();
        device.WaitForIdle();
        Assert.Equal(0ul, device.ReadPresentation().acquisitions);
        byte[] red = [0, 0, 255, 255];
        foreach (var row in ReadBuffer(device, readback).Chunk((int)pitch))
            Assert.All(row.Take(app.FramebufferWidth * 4).Chunk(4), pixel => Assert.Equal(red, pixel));
    }
}
