using System;
using System.Runtime.ExceptionServices;
using KhaozEngine.Gpu;
using Silk.NET.Input;
using Silk.NET.Windowing;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    internal GpuWindowKind WindowHandleKind
    {
        get;
        set
        {
            field = value;
            _bounds.AnswersLate = value is GpuWindowKind.X11 or GpuWindowKind.Wayland;
        }
    }

    /// <summary>A clock in milliseconds that never goes back.</summary>
    internal Func<long> WindowClock { get; set; } = static () => Environment.TickCount64;

    internal AppWindow(IWindow window, IGpuDevice device, IInputContext? input = null)
    {
        _window = window;
        _input = input;
        _device = device;
        _gpu = new(device, null, null, new GpuBackendSelection(device.Backend, GpuBackendSource.OsProbe, null),
            ownsDevice: true);
        _cl = device.Factory.CreateCommandList();
        WireSilkFramebufferResize();
    }

    void WireSilkFramebufferResize()
    {
        SilkWindow.FramebufferResize += size =>
        {
            if (!DisposalStarted) _device.ResizeSwapchain((uint)size.X, (uint)size.Y);
        };
    }

    void ShowSilkWindow()
    {
        SilkWindow.IsVisible = true;
        var pixels = SilkWindow.FramebufferSize;
        if (pixels.X > 0 && pixels.Y > 0)
            _device.ResizeSwapchain((uint)pixels.X, (uint)pixels.Y);
    }

    void HideSilkWindow()
    {
        try
        {
            // GLFW ignores hide in fullscreen. https://www.glfw.org/docs/latest/group__window.html
            if (SilkWindow.WindowState == WindowState.Fullscreen) SetSilkIconified(true);
        }
        finally { SilkWindow.IsVisible = false; }
    }

    void RunSilkLoop(Func<ExceptionDispatchInfo?> getFrameFailure)
    {
        // Silk's default loop resets the GLFW window before the GPU releases its borrowed handle.
        bool stepActive = false;
        SilkWindow.Run(() =>
        {
            // GLFW refresh re-enters this step while processing native events.
            // https://github.com/dotnet/Silk.NET/blob/v2.23.0/src/Windowing/Silk.NET.Windowing.Glfw/GlfwWindow.cs#L704
            bool nested = stepActive;
            stepActive = true;
            try
            {
                if (getFrameFailure() is null) SilkWindow.DoEvents();
                if (getFrameFailure() is null && !SilkWindow.IsClosing) SilkWindow.DoUpdate();
                if (getFrameFailure() is null && !SilkWindow.IsClosing) SilkWindow.DoRender();
            }
            finally { stepActive = nested; }
            if (!nested) getFrameFailure()?.Throw();
        });
        SilkWindow.DoEvents();
        getFrameFailure()?.Throw();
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
