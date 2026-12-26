using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Windowing;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Opens the AppWindow a scene scenario draws into, on a window host or on the fixture's own layer without a system window.</summary>
internal static class WindowSceneHost
{
    internal const string Layer = "layer";
    internal const int Width = 96, Height = 72;

    [SupportedOSPlatform("macos")]
    internal static AppWindow Open(MetalWindowFrameFixture fixture, string host, int width = Width, int height = Height)
    {
        if (host != Layer)
        {
            GpuBackendProviders.Register(GpuBackendKind.MetalNative, new CppMetalProvider());
            return new AppWindow("Native scene", width, height, PresentMode.Vsync, FrameCap.Auto,
                GpuBackendKind.MetalNative, focusOnLaunch: false);
        }

        // A readable layer, because CopyDrawable refuses a drawable that is framebuffer only.
        var device = fixture.Open(split: true);
        var window = new AppWindow(LayerWindow.Create(new(width, height)), device, DefaultProxy.For<IInputContext>());
        device.ResizeSwapchain((uint)window.FramebufferWidth, (uint)window.FramebufferHeight);
        device.Present();
        return window;
    }
}

/// <summary>Answers every member with an empty value.</summary>
public class DefaultProxy : DispatchProxy
{
    internal static T For<T>() where T : class => Create<T, DefaultProxy>();

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        var type = method!.ReturnType;
        if (type == typeof(void)) return null;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            return Array.CreateInstance(type.GetGenericArguments()[0], 0);
        return type.IsValueType ? Activator.CreateInstance(type) : null;
    }
}

/// <summary>A window with twice as many pixels as points that no system knows, for an AppWindow over the fixture's layer.</summary>
public class LayerWindow : DefaultProxy
{
    // A window without a monitor makes Silk start GLFW to look for one.
    readonly IMonitor _monitor = For<IMonitor>();
    Vector2D<int> _size;
    Action<double>? _render;
    Action<Vector2D<int>>? _resized;
    bool _closing;

    internal static IWindow Create(Vector2D<int> size)
    {
        var window = Create<IWindow, LayerWindow>();
        ((LayerWindow)(object)window)._size = size;
        return window;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        object? value = args is { Length: > 0 } ? args[0] : null;
        switch (method!.Name)
        {
            case "get_Monitor": return _monitor;
            case "get_Size": return _size;
            case "get_FramebufferSize": return _size * 2;
            case "get_IsClosing": return _closing;
            case "set_Size":
                _size = (Vector2D<int>)value!;
                _resized?.Invoke(_size * 2);
                return null;
            case "add_FramebufferResize": _resized += (Action<Vector2D<int>>)value!; return null;
            case "add_Render": _render += (Action<double>)value!; return null;
            case "remove_Render": _render -= (Action<double>)value!; return null;
            case nameof(IWindow.DoRender): _render?.Invoke(1d / 60); return null;
            case nameof(IWindow.Close): _closing = true; return null;
            case nameof(IWindow.Run):
                while (!_closing) ((Action)value!)();
                return null;
            default: return base.Invoke(method, args);
        }
    }
}
