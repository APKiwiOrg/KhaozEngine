using System;
using System.Collections.Generic;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Windowing;

namespace KhaozEngine.Probes.VulkanWindow;

sealed record PresentIdleStep(string Phase, string Mode, uint Width, uint Height, ulong Generation, ulong Presents,
    int DriverResult);

/// <summary>Replaces the swapchain by size and by window mode, and presents on each one until the old one can retire.</summary>
sealed class PresentIdleSmoke(AppWindow window, List<PresentIdleStep> steps, Action<string> begin)
{
    const ulong SettledPresents = 8;
    static readonly string[] Phases = ["initial", "resized", "fullscreen", "windowed"];

    readonly CppGpuWindowDevice _device = (CppGpuWindowDevice)window.GpuDevice;
    ulong _generation;
    ulong? _settling;

    internal void Run()
    {
        begin(Phases[0]);
        // The default policy would hold an unfocused window to 15 Hz.
        window.BackgroundThrottle = window.BackgroundThrottle with { ThrottleWhenUnfocused = false };
        window.Run(_ => { }, _ => Prepare());
        if (steps.Count != Phases.Length)
            throw new InvalidOperationException("The window closed before every swapchain was replaced.");
    }

    void Prepare()
    {
        if (steps.Count == Phases.Length) return;
        var observed = _device.ReadPresentationObservation();
        var frame = observed.legacy;
        if (!Shows(frame.width, frame.height) || frame.generation <= _generation)
        {
            _settling = null;
            return;
        }
        _settling ??= frame.presents;
        if (frame.presents < _settling + SettledPresents) return;

        steps.Add(new(Phases[steps.Count], window.WindowMode.ToString(), frame.width, frame.height, frame.generation,
            frame.presents, observed.present_result));
        (_generation, _settling) = (frame.generation, null);
        if (steps.Count < Phases.Length) begin(Phases[steps.Count]);
        switch (steps.Count)
        {
            case 1: window.Resize(480, 360); break;
            case 2: window.WindowMode = WindowMode.BorderlessFullscreen; break;
            case 3: window.WindowMode = WindowMode.Windowed; break;
            default: window.Close(); break;
        }
    }

    bool Shows(uint width, uint height) => (width, height) == ((uint)window.FramebufferWidth, (uint)window.FramebufferHeight)
        && steps.Count switch
        {
            0 => (width, height) == (320, 240),
            2 => width > 480 && height > 360,
            _ => (width, height) == (480, 360),
        };
}
