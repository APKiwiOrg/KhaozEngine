using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Windowing;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using static KhaozEngine.Tests.Windowing.SilkWindowLifecycleTests;

namespace KhaozEngine.Tests.Windowing;

/// <summary>A Silk window that places itself as GlfwWindow does, with a macOS title bar. Minimized, it reports what Windows does.</summary>
sealed class SilkPlacementHost
{
    internal const int TitleBar = 28;

    Rectangle<int> _bounds = new(50, 50, 640, 480);
    Rectangle<int> _normal;
    Rectangle<int> _beforeFullscreen;
    WindowBorder _border = WindowBorder.Resizable;
    WindowState _state;
    (WindowState State, Rectangle<int> Bounds) _beforeMinimize;
    bool _restoring;
    bool _closing;
    int _fullscreenMonitor;
    Action? _held;
    Action<double>? _render;
    Action<Vector2D<int>>? _moved, _resized;

    /// <summary>The full bounds of each monitor and the work area Silk reports for it, beside a panel on top and one on the left.</summary>
    internal static readonly (Rectangle<int> Full, Rectangle<int> Work)[] Monitors =
    [
        (new(0, 0, 1920, 1080), new(0, 30, 1920, 1010)),
        (new(1920, 0, 1600, 900), new(1980, 0, 1540, 900)),
    ];

    IMonitor[] _monitors = [Monitor(0), Monitor(1)];

    /// <summary>Holds every request until <see cref="Answer"/>, as an X11 window manager that takes its time.</summary>
    internal bool AnswersLate { get; set; }

    internal GpuWindowKind Kind { get; init; }

    /// <summary>Lets a Wayland window be read where CurrentDisplay reads it too.</summary>
    internal bool GivesPosition { get; init; }

    // Every read of the position is an error there, and Silk keeps it.
    bool HidesPosition => Kind == GpuWindowKind.Wayland && !GivesPosition;

    long _now;

    /// <summary>What the player does while the loop runs, one step for each turn.</summary>
    internal Queue<Action> Turns { get; } = new();

    internal AppWindow Open()
    {
        var input = CallbackProxy.Create<IInputContext>((member, _) => member switch
        {
            "get_Mice" => Array.Empty<IMouse>(),
            "get_Gamepads" => Array.Empty<IGamepad>(),
            _ => null,
        });
        var window = new AppWindow(CallbackProxy.Create<IWindow>(Call), new Device(), input)
        {
            RendererInitializesSwapchain = true,
            WindowHandleKind = Kind,
            WindowClock = () => _now,
            SilkMonitorsForTests = () => Array.ConvertAll(_monitors, monitor => (monitor, Monitors[monitor.Index].Full.Origin)),
        };
        window.Resize(_bounds.Size.X, _bounds.Size.Y);
        Settle(window);
        return window;
    }

    /// <summary>Runs the turns in which a window system still has time to answer.</summary>
    internal static void Settle(AppWindow window)
    {
        for (int turn = 0; turn < 11; turn++) window.ServiceWindow();
    }

    internal void RemoveSecondMonitor() => _monitors = [_monitors[0]];

    internal void Drag(int x, int y)
    {
        _bounds.Origin = new(x, y);
        _moved?.Invoke(_bounds.Origin);
    }

    internal void Stretch(int width, int height)
    {
        _bounds.Size = new(width, height);
        _resized?.Invoke(_bounds.Size);
    }

    internal void Answer()
    {
        AnswersLate = false;
        _held?.Invoke();
        _held = null;
    }

    /// <summary>Some X11 desktops take the title bar of a maximized window away.</summary>
    internal void Maximize(bool titled = true)
    {
        _normal = _bounds;
        _state = WindowState.Maximized;
        var work = MonitorHolding(_bounds).Bounds;
        int room = titled ? TitleBar : 0;
        _bounds = new(work.Origin.X, work.Origin.Y + room, work.Size.X, work.Size.Y - room);
        _resized?.Invoke(_bounds.Size);
    }

    internal void Minimize()
    {
        _beforeMinimize = (_state, _bounds);
        (_state, _bounds) = (WindowState.Minimized, new(-32000, -32000, 0, 0));
    }

    /// <summary>Brings the window back as the player does, one state at a time. Answered late, the state comes before the bounds.</summary>
    internal void Restore()
    {
        _restoring = false;
        if (_state == WindowState.Minimized) (_state, _bounds) = _beforeMinimize;
        else if (_state == WindowState.Maximized)
        {
            _state = WindowState.Normal;
            Ask(() => _bounds = _normal);
        }
    }

    static IMonitor Monitor(int index) =>
        CallbackProxy.Create<IMonitor>((member, _) => member switch
        {
            "get_Bounds" => Monitors[index].Work,
            "get_VideoMode" => new VideoMode(Monitors[index].Full.Size, 60),
            "get_Name" => "Monitor",
            "get_Index" => index,
            _ => throw new InvalidOperationException(member),
        });

    IMonitor MonitorHolding(Rectangle<int> bounds) =>
        Array.Find(_monitors, monitor => monitor.Bounds.Contains(bounds.Center)) ?? _monitors[0];

    object? Call(string member, object?[] args)
    {
        switch (member)
        {
            case "get_Position" when HidesPosition: throw new InvalidOperationException(member);
            case "get_Position": return _bounds.Origin;
            case "get_Size": return _bounds.Size;
            case "get_WindowState": return _state;
            case "get_WindowBorder": return _border;
            case "get_Monitor": return _state == WindowState.Fullscreen ? _monitors[_fullscreenMonitor] : MonitorHolding(_bounds);
            case "set_Monitor": SetMonitor((IMonitor)args[0]!); return null;
            case "set_Position": Ask(() => _bounds.Origin = (Vector2D<int>)args[0]!); return null;
            case "set_Size": Ask(() => _bounds.Size = (Vector2D<int>)args[0]!); return null;
            case "set_WindowBorder": SetBorder((WindowBorder)args[0]!); return null;
            case "set_WindowState": SetState((WindowState)args[0]!); return null;
            case "get_FramebufferSize": return _bounds.Size;
            case "get_IsClosing": return _closing;
            case "add_Render": _render += (Action<double>)args[0]!; return null;
            case "remove_Render": _render -= (Action<double>)args[0]!; return null;
            case "add_Move": _moved += (Action<Vector2D<int>>)args[0]!; return null;
            case "remove_Move": _moved -= (Action<Vector2D<int>>)args[0]!; return null;
            case "add_Resize": _resized += (Action<Vector2D<int>>)args[0]!; return null;
            case "remove_Resize": _resized -= (Action<Vector2D<int>>)args[0]!; return null;
            case "Run":
                while (!_closing) ((Action)args[0]!)();
                return null;
            case "DoEvents":
                _now += 25;
                if (Turns.TryDequeue(out var turn)) turn();
                return null;
            case "DoRender": _render?.Invoke(0); return null;
            case "Close": _closing = true; return null;
            case "get_Native":
            case "set_IsVisible":
            case "add_FramebufferResize":
            case "DoUpdate":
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

    // A fullscreen window goes to the monitor, and any other one to its work area's origin.
    void SetMonitor(IMonitor monitor)
    {
        if (_state != WindowState.Fullscreen) Ask(() => _bounds.Origin = monitor.Bounds.Origin);
        else (_bounds, _fullscreenMonitor) = (Monitors[monitor.Index].Full, monitor.Index);
    }

    void SetState(WindowState state)
    {
        if (_state != WindowState.Fullscreen) _beforeFullscreen = _bounds;
        else if (state != WindowState.Fullscreen) (_state, _bounds) = (WindowState.Normal, _beforeFullscreen);

        // Silk's WindowState setter enters fullscreen on the primary monitor, wherever the window is.
        if (state == WindowState.Fullscreen) (_state, _bounds, _fullscreenMonitor) = (state, Monitors[0].Full, 0);
        else if (state == WindowState.Normal && _state != WindowState.Normal)
        {
            // macOS zooms back with a toggle, so a second request before the answer can maximize the window again.
            if (_restoring) throw new InvalidOperationException("The window was asked to restore twice.");
            _restoring = true;
            Ask(Restore);
        }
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
        void IGpuDevice.Submit(IGpuCommandList commands) { }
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
        void IGpuDevice.Present() { }
        void IDisposable.Dispose() { }
    }
}
