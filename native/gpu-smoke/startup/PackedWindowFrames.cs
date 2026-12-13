#if PACKED_GPU_WINDOW
using System;
using System.Collections.Generic;
using System.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Probes.WindowSystem;
using KhaozEngine.Windowing;
using static KhaozEngine.Native.Interop.khaoz_gpu_presentation_flag;

namespace KhaozEngine.Smoke.GpuStartup;

internal sealed class PackedWindowFrames(AppWindow window)
{
    internal const int InitialWidth = 320, InitialHeight = 240;
    const int ResizedWidth = 480, ResizedHeight = 360;

    readonly WindowCapture _capture = new();
    readonly IGpuSwapchainCapture _source = (IGpuSwapchainCapture)window.GpuDevice;
    readonly IGpuFramebuffer _framebuffer = window.GpuDevice.SwapchainFramebuffer
        ?? throw new InvalidOperationException("The window did not expose a swapchain framebuffer.");
    readonly Stopwatch _deadline = new();
    PackedWindowFrame? _recording;

    internal List<PackedWindowFrame> Frames { get; } = [];

    internal void Run()
    {
        window.RendererInitializesSwapchain = true;
        window.AddCaptureTap(_capture);
        _deadline.Start();
        window.Run(Record, Prepare);
        if (Frames.Count != 2 || window.Exists)
            throw new InvalidOperationException("The window did not close after both captures.");
    }

    void Prepare(Frame frame)
    {
        if (_capture.Frame is { } pixels && _recording is { } recorded)
        {
            string expected = Frames.Count == 0 ? "ff0000ff" : "0000ffff";
            if (!pixels.Uniform || pixels.Rgba != expected || pixels.Width != recorded.FramebufferWidth
                || pixels.Height != recorded.FramebufferHeight)
                throw new InvalidOperationException($"The {pixels.Phase} screenshot did not match the rendered frame.");

            var present = recorded.Present;
            if (present is not null && window.GpuDevice is CppGpuWindowDevice vulkan)
            {
                var observation = vulkan.ReadPresentationObservation();
                if (observation.present_attempts <= present.AttemptsBefore || observation.present_result is not (0 or 1000001003))
                    throw new InvalidOperationException("The captured Vulkan frame did not reach the presentation queue.");
                present = present with { AttemptsAfter = observation.present_attempts, DriverResult = observation.present_result };
            }

            Frames.Add(recorded with { Screenshot = pixels, Present = present });
            _capture.Frame = null;
            _recording = null;
            if (Frames.Count == 2)
            {
                window.Close();
                return;
            }
            window.Resize(ResizedWidth, ResizedHeight);
            window.PresentMode = PresentMode.Immediate;
        }

        if (_deadline.Elapsed > TimeSpan.FromSeconds(30))
            throw new TimeoutException($"The window did not complete capture {Frames.Count + 1}.");
    }

    void Record(Frame frame)
    {
        if (frame.RenderSuppressed || Frames.Count == 2) return;

        bool initial = Frames.Count == 0;
        frame.Commands.SetFramebuffer(_framebuffer);
        frame.Commands.ClearColorTarget(0, initial ? new Color(1, 0, 0, 1) : new Color(0, 0, 1, 1));
        if (frame.LogicalWidth != (initial ? InitialWidth : ResizedWidth)
            || frame.LogicalHeight != (initial ? InitialHeight : ResizedHeight)
            || frame.Width <= 0 || frame.Height <= 0
            || _framebuffer.Width != frame.Width || _framebuffer.Height != frame.Height
            || !_source.SwapchainCopyable) return;

        var (effective, present) = ReadPresentation();
        if (effective != initial || present?.Mode == uint.MaxValue) return;
        bool requested = window.PresentMode == PresentMode.Vsync;
        _capture.Phase = initial ? "initial" : "resized";
        _capture.Vsync = effective;
        _recording = new(frame.LogicalWidth, frame.LogicalHeight, frame.Width, frame.Height, requested,
            effective, present, Screenshot: null);
    }

    unsafe (bool Effective, PackedVulkanPresent? Present) ReadPresentation()
    {
        if (window.GpuDevice is CppMetalWindowDevice metal)
            return (HasVsync(metal.ReadPresentation().flags), null);
        var facts = ((CppGpuWindowDevice)window.GpuDevice).ReadPresentationObservation();
        ReadOnlySpan<uint> modes = facts.supported_modes;
        return (HasVsync(facts.legacy.flags), new(facts.present_mode, modes[..checked((int)facts.supported_mode_count)].ToArray(),
            facts.legacy.generation, facts.present_attempts));
    }

    static bool HasVsync(uint flags) => (flags & (uint)KHAOZ_GPU_PRESENTATION_VSYNC) != 0;
}

internal sealed record PackedWindowFrame(int LogicalWidth, int LogicalHeight, int FramebufferWidth, int FramebufferHeight,
    bool RequestedVsync, bool EffectiveVsync, PackedVulkanPresent? Present, CapturedPixels? Screenshot);

internal sealed record PackedVulkanPresent(uint Mode, uint[] SupportedModes, ulong Generation, ulong AttemptsBefore,
    ulong? AttemptsAfter = null, int? DriverResult = null);
#endif
