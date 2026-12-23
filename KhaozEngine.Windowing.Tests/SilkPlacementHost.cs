using System;
using KhaozEngine.Gpu;
using KhaozEngine.Windowing;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using static KhaozEngine.Tests.Windowing.SilkWindowLifecycleTests;

namespace KhaozEngine.Tests.Windowing;

/// <summary>A Silk window that places itself as GlfwWindow does, with a macOS title bar.</summary>
sealed class SilkPlacementHost
{
    const int TitleBar = 28;

    Rectangle<int> _bounds = new(50, 50, 640, 480);
    Rectangle<int> _normal;
    Rectangle<int> _beforeFullscreen;
    WindowBorder _border = WindowBorder.Resizable;
    WindowState _state;
    bool _maximizedBeforeMinimize;
    Action? _held;

    /// <summary>The full bounds of each monitor and the work area Silk reports for it.</summary>
    internal static readonly (Rectangle<int> Full, Rectangle<int> Work)[] Monitors =
    [
        (new(0, 0, 1920, 1080), new(0, 0, 1920, 1040)),
        (new(1920, 0, 1600, 900), new(1920, 0, 1600, 860)),
    ];

    readonly IMonitor[] _monitors = Array.ConvertAll(Monitors, Monitor);

    /// <summary>As on X11, where the window manager answers a request after the call that made it.</summary>
    internal bool AnswersLate { get; set; }

    internal AppWindow Open()
    {
        var window = new AppWindow(CallbackProxy.Create<IWindow>(Call), new Device()) { SilkMonitorsForTests = () => _monitors };
        window.Resize(_bounds.Size.X, _bounds.Size.Y);
        return window;
    }

    internal void Drag(int x, int y) => _bounds.Origin = new(x, y);

    internal void Answer()
    {
        AnswersLate = false;
        _held?.Invoke();
        _held = null;
    }

    internal void Maximize()
    {
        _normal = _bounds;
        _state = WindowState.Maximized;
        var work = MonitorHolding(_bounds).Bounds;
        _bounds = new(work.Origin.X, work.Origin.Y + TitleBar, work.Size.X, work.Size.Y - TitleBar);
    }

    internal void Minimize()
    {
        _maximizedBeforeMinimize = _state == WindowState.Maximized;
        if (!_maximizedBeforeMinimize) _normal = _bounds;
        _state = WindowState.Minimized;
        _bounds = new(-32000, -32000, 0, 0);
    }

    static IMonitor Monitor((Rectangle<int> Full, Rectangle<int> Work) monitor) =>
        CallbackProxy.Create<IMonitor>((member, _) => member switch
        {
            "get_Bounds" => monitor.Work,
            "get_VideoMode" => new VideoMode(monitor.Full.Size, 60),
            "get_Name" => "Monitor",
            _ => throw new InvalidOperationException(member),
        });

    IMonitor MonitorHolding(Rectangle<int> bounds) =>
        Array.Find(_monitors, monitor => monitor.Bounds.Contains(bounds.Center)) ?? _monitors[0];

    object? Call(string member, object?[] args)
    {
        switch (member)
        {
            case "get_Position": return _bounds.Origin;
            case "get_Size": return _bounds.Size;
            case "get_WindowState": return _state;
            case "get_WindowBorder": return _border;
            case "get_Monitor": return _state == WindowState.Fullscreen ? _monitors[0] : MonitorHolding(_bounds);
            case "set_Position": Ask(() => _bounds.Origin = (Vector2D<int>)args[0]!); return null;
            case "set_Size": Ask(() => _bounds.Size = (Vector2D<int>)args[0]!); return null;
            case "set_WindowBorder": SetBorder((WindowBorder)args[0]!); return null;
            case "set_WindowState": SetState((WindowState)args[0]!); return null;
            case "get_Native":
            case "set_IsVisible":
            case "add_FramebufferResize":
            case "Dispose": return null;
            default: throw new InvalidOperationException(member);
        }
    }

    void Ask(Action request)
    {
        if (AnswersLate) _held += request;
        else request();
    }

    // The frame stays where it is, so the client area takes the title bar's room.
    void SetBorder(WindowBorder border)
    {
        if (border != _border && _state != WindowState.Fullscreen)
        {
            int room = border == WindowBorder.Hidden ? TitleBar : -TitleBar;
            Ask(() => _bounds = new(_bounds.Origin.X, _bounds.Origin.Y - room, _bounds.Size.X, _bounds.Size.Y + room));
        }
        _border = border;
    }

    void SetState(WindowState state)
    {
        if (_state != WindowState.Fullscreen) _beforeFullscreen = _bounds;
        else if (state != WindowState.Fullscreen) (_state, _bounds) = (WindowState.Normal, _beforeFullscreen);

        if (state == WindowState.Fullscreen) (_state, _bounds) = (state, Monitors[0].Full);
        else if (state == WindowState.Normal && _state != WindowState.Normal) Ask(Restore);
    }

    void Restore()
    {
        var normal = _normal;
        if (_state == WindowState.Minimized && _maximizedBeforeMinimize)
        {
            _bounds = normal;
            Maximize();
        }
        else if (_state != WindowState.Normal) (_state, _bounds) = (WindowState.Normal, normal);
    }

    sealed class Device : IGpuDevice
    {
        GpuBackendKind IGpuDevice.Backend => GpuBackendKind.VulkanNative;
        GpuCapabilities IGpuDevice.Capabilities => default;
        IGpuFramebuffer? IGpuDevice.SwapchainFramebuffer => null;
        IGpuSampler IGpuDevice.PointSampler => throw new NotSupportedException();
        IGpuSampler IGpuDevice.LinearSampler => throw new NotSupportedException();
        bool IGpuDevice.SyncToVerticalBlank { get; set; }
        IGpuResourceFactory IGpuDevice.Factory => CallbackProxy.Create<IGpuResourceFactory>(
            (_, _) => CallbackProxy.Create<IGpuCommandList>((_, _) => null));
        void IGpuDevice.Submit(IGpuCommandList commands) => throw new NotSupportedException();
        void IGpuDevice.Submit(IGpuCommandList commands, IGpuFence fence) => throw new NotSupportedException();
        void IGpuDevice.WaitForIdle() { }
        void IGpuDevice.UpdateBuffer<T>(IGpuBuffer buffer, uint offset, ReadOnlySpan<T> data) => throw new NotSupportedException();
        void IGpuDevice.UpdateBuffer<T>(IGpuBuffer buffer, uint offset, T[] data) => throw new NotSupportedException();
        void IGpuDevice.UpdateBuffer<T>(IGpuBuffer buffer, uint offset, in T data) => throw new NotSupportedException();
        void IGpuDevice.UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height) => throw new NotSupportedException();
        void IGpuDevice.UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height,
            uint mipLevel, uint arrayLayer) => throw new NotSupportedException();
        MappedData IGpuDevice.Map(IGpuTexture staging, GpuMapMode mode) => throw new NotSupportedException();
        MappedData IGpuDevice.Map(IGpuBuffer staging, GpuMapMode mode) => throw new NotSupportedException();
        void IGpuDevice.Unmap(IGpuTexture staging) => throw new NotSupportedException();
        void IGpuDevice.Unmap(IGpuBuffer staging) => throw new NotSupportedException();
        void IGpuDevice.ResizeSwapchain(uint width, uint height) { }
        void IGpuDevice.Present() => throw new NotSupportedException();
        void IDisposable.Dispose() { }
    }
}
