using System;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Metal.Internal.ObjC;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Probes.WindowSystem;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_platform_reason;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class MetalCandidateWindowFrameGpuTests
{
    [MetalWindowFixtureFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task SdlAppWindowResizeForwardsTheFramebufferExtent()
        => Run("appwindow-resize-sdl", MetalWindowFixtureFactAttribute.Fixture, sdlHost: true);

    [MetalWindowFixtureFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task SdlAppWindowKeepsItsWindowUntilNativeCloseFinishes()
        => Run("appwindow-close-sdl", MetalWindowFixtureFactAttribute.Fixture, sdlHost: true);

    static AppWindow OpenSdlWindow(string title)
    {
        GpuBackendProviders.Register(GpuBackendKind.MetalNative, new CppMetalProvider());
        var app = new AppWindow(title, 64, 48, PresentMode.Vsync, FrameCap.Auto, GpuBackendKind.MetalNative,
            focusOnLaunch: false);
        Assert.IsType<CppMetalWindowDevice>(app.GpuDevice);
        Assert.Equal(("sdl", "platform-window"), (PlatformWindow.Host(app), PlatformWindow.Route(app)));
        Assert.Equal(KHAOZ_PLATFORM_REASON_WINDOW_LEASED, DestroyPlatformWindow(app.NativeWindowForTests));
        return app;
    }

    static unsafe khaoz_platform_reason DestroyPlatformWindow(nint window)
    {
        khaoz_platform_result result;
        KhaozNative.khaoz_platform_window_destroy((khaoz_platform_window*)window, &result);
        return (khaoz_platform_reason)result.reason;
    }

    static unsafe nint CocoaWindow(AppWindow app)
    {
        khaoz_platform_native_handles handles;
        KhaozNative.khaoz_platform_window_native_handles((khaoz_platform_window*)app.NativeWindowForTests, &handles);
        Assert.Equal(khaoz_platform_window_kind.KHAOZ_PLATFORM_WINDOW_KIND_COCOA, (khaoz_platform_window_kind)handles.kind);
        return (nint)handles.window;
    }

    [SupportedOSPlatform("macos")]
    static void VerifySdlAppWindowResize(MetalWindowFrameFixture host)
    {
        using var app = OpenSdlWindow("Hidden SDL Metal resize");
        var device = (CppMetalWindowDevice)app.GpuDevice;
        var framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
        Assert.Equal(new GpuWindowHandle(GpuWindowKind.Cocoa, CocoaWindow(app)), app.PresentationHandle);
        var layer = new CAMetalLayer(new NSWindow(app.PresentationHandle.Handle).ContentView().Layer());
        var startup = (app.FramebufferWidth, app.FramebufferHeight);
        Assert.Equal(((uint)startup.FramebufferWidth, (uint)startup.FramebufferHeight), (framebuffer.Width, framebuffer.Height));
        var opened = device.ReadPresentation();

        app.Resize(80, 60);
        app.ServiceWindow();
        var before = device.ReadPresentation();
        Assert.NotEqual(startup, (app.FramebufferWidth, app.FramebufferHeight));
        Assert.Equal(((uint)app.FramebufferWidth, (uint)app.FramebufferHeight), (framebuffer.Width, framebuffer.Height));
        Assert.Equal((opened.generation + 1, opened.presents), (before.generation, before.presents));

        app.Resize(96, 72);
        app.ServiceWindow();
        device.Present();

        var pixels = (Width: app.FramebufferWidth, Height: app.FramebufferHeight);
        var after = device.ReadPresentation();
        Assert.Equal((96, 72), (app.WindowWidth, app.WindowHeight));
        Assert.NotEqual(startup, pixels);
        Assert.Equal((double)pixels.Width, layer.DrawableSize().Width);
        Assert.Equal((double)pixels.Height, layer.DrawableSize().Height);
        Assert.Equal(before.generation + 1, after.generation);
        VerifyHiddenFrame(host, app);
        Assert.Equal(after.generation, device.ReadPresentation().generation);

        nint window = app.NativeWindowForTests;
        app.Dispose();
        Assert.Equal(khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE, NativePresentationStatus(device.Identity));
        Assert.Equal(KHAOZ_PLATFORM_REASON_STALE_HANDLE, DestroyPlatformWindow(window));
        VerifySdlControlResize();
    }

    [SupportedOSPlatform("macos")]
    static void VerifySdlControlResize()
    {
        using var control = new BackendProviderScope(GpuBackendKind.MetalNative, KhaozEngineMetal.CreateControl());
        using var app = new AppWindow("Hidden SDL Metal control", 64, 48, PresentMode.Vsync, FrameCap.Auto,
            GpuBackendKind.MetalNative, focusOnLaunch: false);
        var framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(Assert.IsType<MetalGpuDevice>(app.GpuDevice).SwapchainFramebuffer);
        Assert.Equal(("sdl", "borrowed-handles"), (PlatformWindow.Host(app), PlatformWindow.Route(app)));

        app.Resize(96, 72);
        app.ServiceWindow();
        app.GpuDevice.Present();

        Assert.Equal((96, 72), (app.WindowWidth, app.WindowHeight));
        Assert.Equal(((uint)app.FramebufferWidth, (uint)app.FramebufferHeight), (framebuffer.Width, framebuffer.Height));
    }

    [SupportedOSPlatform("macos")]
    static void VerifySdlAppWindowClose(MetalWindowFrameFixture host)
    {
        using var companion = OpenSdlWindow("Hidden SDL Metal companion");
        var closing = OpenSdlWindow("Hidden SDL Metal close");
        closing.CloseRetry = new() { LimitMilliseconds = 0 };
        nint window = closing.NativeWindowForTests;
        var device = (CppMetalWindowDevice)closing.GpuDevice;
        using (var commands = device.Factory.CreateCommandList())
        {
            commands.Begin();
            using var hold = host.HoldCommands(device, commands);
            commands.SetFramebuffer(Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer));
            commands.ClearColorTarget(0, new Color(1, 0, 0));
            commands.End();
            device.Submit(commands);
            device.Present();

            var pending = Assert.Throws<MetalPresentationException>(closing.Dispose);
            Assert.Equal(MetalPresentationRefusal.CloseInconclusive, pending.Reason);
            Assert.Equal(GpuWindowKind.Cocoa, pending.WindowKind);
            Assert.False(closing.IsDisposed);
            Assert.Equal(KHAOZ_PLATFORM_REASON_WINDOW_LEASED, DestroyPlatformWindow(window));
            VerifyHiddenFrame(host, companion);
        }

        closing.Dispose();
        Assert.True(closing.IsDisposed);
        Assert.Equal(KHAOZ_PLATFORM_REASON_STALE_HANDLE, DestroyPlatformWindow(window));
        VerifyHiddenFrame(host, companion);
        companion.Dispose();

        using var successor = OpenSdlWindow("Hidden SDL Metal successor");
        VerifyHiddenFrame(host, successor);
    }
}
