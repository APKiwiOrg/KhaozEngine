using System;
using KhaozEngine.Gpu;
using Silk.NET.Windowing;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    internal GpuWindowKind WindowHandleKind { get; private set; }

    internal AppWindow(IWindow window, IGpuDevice device)
    {
        _window = window;
        _device = device;
        _gpu = new(device, null, null, new GpuBackendSelection(device.Backend, GpuBackendSource.OsProbe, null),
            ownsDevice: true);
        _cl = device.Factory.CreateCommandList();
    }

    void ShowSilkWindow()
    {
        SilkWindow.IsVisible = true;
        var pixels = SilkWindow.FramebufferSize;
        if (pixels.X > 0 && pixels.Y > 0)
            _device.ResizeSwapchain((uint)pixels.X, (uint)pixels.Y);
    }

    void RunSilkLoop()
    {
        // Silk's default loop resets the GLFW window before the GPU releases its borrowed handle.
        SilkWindow.Run(() =>
        {
            SilkWindow.DoEvents();
            if (!SilkWindow.IsClosing) SilkWindow.DoUpdate();
            if (!SilkWindow.IsClosing) SilkWindow.DoRender();
        });
        SilkWindow.DoEvents();
    }

    internal static Action<double> CreateSilkFrameHandler(Action<double> render)
    {
        bool active = false;
        return delta =>
        {
            // Silk invokes its frame callback synchronously when GLFW reports a refresh during resize.
            if (active) return;
            active = true;
            try { render(delta); }
            finally { active = false; }
        };
    }

    internal void SetSilkIconified(bool iconified)
        => SilkWindow.WindowState = iconified ? WindowState.Minimized : WindowState.Normal;
}
