using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Platform;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Silk.NET.Windowing.Glfw;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    IDisposable? _clipboardRegistration;

    /// <summary>Creates a hidden window with the requested graphics backend, presentation, frame cap and launch focus.</summary>
    public AppWindow(string title, int width, int height, PresentMode presentMode, FrameCap frameCap,
        GpuBackendKind? backendPreference = null, bool focusOnLaunch = true)
        : this(title, width, height, presentMode, frameCap, backendPreference, focusOnLaunch, null, null,
            WindowHostChoice.RequireForWindow()) { }

    AppWindow(string title, int width, int height, PresentMode presentMode, FrameCap frameCap,
        GpuBackendKind? backendPreference, bool focusOnLaunch, (float Fraction, float MaxScale)? fit,
        Func<GpuDeviceContext>? headlessDevice, WindowHost host, GpuWindowKind replayKind = default)
    {
        _requestedCap = frameCap;
        _presentMode = presentMode;
        _owed.Size = new Vector2D<int>(width, height);
        _maxFrames = int.TryParse(Environment.GetEnvironmentVariable("KE_MAX_FRAMES"), out int limit) && limit > 0
            ? limit : 0;
        ResolveLaunchPlacement(focusOnLaunch);
        try
        {
            if (host == WindowHost.Sdl)
            {
                _nativeWindow = CreateNativeWindow(title, width, height);
                _nativeWindowKind = replayKind;
                var handle = headlessDevice is null ? GetNativeGpuHandle() : default;
                RegisterNativeWindow(fit);
                var metrics = ReadNativeMetrics();
                _nativeSwapchainSize = (metrics.drawable_width, metrics.drawable_height);
                _gpu = headlessDevice?.Invoke() ?? CreateWindowDevice(handle,
                    metrics.drawable_width, metrics.drawable_height, backendPreference);
            }
            else
            {
                GlfwWindowing.RegisterPlatform();
                _window = Window.Create(WindowOptions.Default with
                {
                    Size = _owed.Size,
                    Title = title,
                    API = GraphicsAPI.None,
                    IsVisible = false,
                });
                ApplyFocusHints(_launch.Hints);
                SilkWindow.Initialize();
                _gpu = CreateWindowDevice(BuildHandle(SilkWindow), width, height, backendPreference);
            }

            _device = _gpu.GpuDevice;
            _cl = _device.Factory.CreateCommandList();
            ApplyFrameCap();
            if (UsesNativeWindow) RegisterNativeClipboard();
            else
            {
                WireSilkFramebufferResize();
                _input = SilkWindow.CreateInput();
                WireInput();
                RegisterSilkClipboard();
                WireNativeGestures();
            }
        }
        catch
        {
            if (UsesNativeWindow || _window is not null) DisposeAfterFailedInitialization();
            throw;
        }
    }

    void DisposeAfterFailedInitialization()
    {
        try { Dispose(); } catch { }
    }

    GpuDeviceContext CreateWindowDevice(GpuWindowHandle handle, int width, int height, GpuBackendKind? preference)
    {
        GpuBackends.RegisterResolvedIfUnregistered(preference);
        WindowHandleKind = handle.Kind;
        var device = new GpuWindowedDeviceRequest(handle, (uint)Math.Max(1, width), (uint)Math.Max(1, height),
            SyncToVerticalBlank: _presentMode == PresentMode.Vsync);
        return GpuDeviceContext.CreateForWindow(
            new GpuWindowHostRequest(device, DrawableAvailable: false, PlatformWindow: _nativeWindow), preference);
    }

    void RegisterSilkClipboard()
    {
        nint glfwWindow = SilkWindow.Native?.Glfw ?? 0;
        if (glfwWindow == 0) return;
        RegisterClipboardProvider(
            () => GlfwClipboard.ReadText(glfwWindow),
            text => GlfwClipboard.WriteText(glfwWindow, text));
    }

    internal void RegisterClipboardProvider(Func<string?> read, Func<string, bool> write)
        => _clipboardRegistration = Clipboard.RegisterScopedTextProvider(read, write);

    internal static AppWindow CreateNativeReplayWindow(string title, Func<GpuDeviceContext> headlessDevice,
        GpuWindowKind kind = default, int width = 64, int height = 48, (float Fraction, float MaxScale)? fit = null)
    {
        var host = WindowHostChoice.ForWindow.Require();
        if (host != WindowHost.Sdl) throw new InvalidOperationException("The replay requires the native window provider.");
        return new AppWindow(title, width, height, PresentMode.Immediate, FrameCap.Uncapped, null, false, fit,
            headlessDevice, host, kind);
    }
}
