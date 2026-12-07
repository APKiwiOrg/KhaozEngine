using System;
using KhaozEngine.Primitives;
using KhaozEngine.Windowing;

namespace KhaozEngine.Probes.VulkanWindow;

sealed class PhysicalWindowSmoke(AppWindow window)
{
    (int Width, int Height, int LogicalWidth, int LogicalHeight, int Monitor, PresentMode Present, WindowMode Mode) _last;
    bool _blue;

    internal void Run()
    {
        Console.WriteLine("F11 toggles fullscreen. V toggles VSync. Space changes colour. Escape closes.");
        window.Run(_ => { }, Prepare);
    }

    void Prepare(Frame frame)
    {
        var input = frame.Input;
        if (input.WasPressed(Key.F11))
            window.WindowMode = window.WindowMode == WindowMode.Windowed
                ? WindowMode.BorderlessFullscreen : WindowMode.Windowed;
        if (input.WasPressed(Key.V))
            window.PresentMode = window.PresentMode == PresentMode.Vsync ? PresentMode.Immediate : PresentMode.Vsync;
        if (input.WasPressed(Key.Space))
        {
            _blue = !_blue;
            window.ClearColor = _blue ? new Color(0f, 0f, 1f, 1f) : new Color(1f, 0f, 0f, 1f);
        }
        if (input.WasPressed(Key.Escape)) window.Close();

        var current = (window.FramebufferWidth, window.FramebufferHeight, window.LogicalWidth, window.LogicalHeight,
            window.CurrentMonitorIndex, window.PresentMode, window.WindowMode);
        if (current == _last) return;
        _last = current;
        Console.WriteLine($"framebuffer={current.FramebufferWidth}x{current.FramebufferHeight} "
            + $"logical={current.LogicalWidth}x{current.LogicalHeight} monitor={current.CurrentMonitorIndex} "
            + $"present={current.PresentMode} mode={current.WindowMode}");
    }
}
