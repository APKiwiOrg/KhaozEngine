using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Probes.WindowSystem;
using static KhaozEngine.Native.Interop.khaoz_gpu_presentation_flag;
using KhaozEngine.Windowing;

namespace KhaozEngine.Probes.VulkanWindow;

sealed class WindowSmoke(AppWindow window, SmokeReceipt receipt, bool minimize)
{
    static readonly Color Red = new(1f, 0f, 0f, 1f);
    static readonly Color Blue = new(0f, 0f, 1f, 1f);
    static readonly Step[] Steps =
    [
        new("initial", 320, 240, true, Red),
        new("resized", 480, 360, true, Blue),
        new("restored", 320, 240, true, Red),
        new("immediate", 320, 240, false, Blue),
        new("unminimized", 320, 240, false, Red),
    ];
    readonly WindowCapture _capture = new();
    readonly IGpuSwapchainCapture _source = (IGpuSwapchainCapture)window.GpuDevice;
    readonly IGpuFramebuffer _framebuffer = window.GpuDevice.SwapchainFramebuffer
        ?? throw new InvalidOperationException("The device did not expose a swapchain framebuffer.");
    int _step;
    int _iconify;
    ulong _before;
    int? _mode;
    int[]? _supportedModes;
    ulong _generation;

    internal string Operation { get; private set; } = "initial";

    internal void Run()
    {
        SetOperation("initial");
        _source.SwapchainCopySourceRequested = true;
        window.AddCaptureTap(_capture);
        window.RendererInitializesSwapchain = true;
        window.Run(Record, Prepare);
        if (receipt.Frames.Count != (minimize ? Steps.Length : Steps.Length - 1))
            throw new InvalidOperationException("Window closed before every step reported a real present.");
    }

    void Record(Frame frame)
    {
        if (frame.RenderSuppressed) return;
        frame.Commands.SetFramebuffer(_framebuffer);
        frame.Commands.ClearColorTarget(0, Steps[Math.Min(_step, Steps.Length - 1)].Color);
    }

    void Prepare(Frame frame)
    {
        if (_capture.Frame is { } pixels)
        {
            var captured = new CapturedFrame(pixels);
            var present = ObservePresent();
            bool attempted = present.Count > _before;
            captured.DriverResult = attempted ? present.Result : null;
            captured.Present = !attempted ? "missing" : present.Result is 0 or 1000001003 ? "accepted" : "rejected";
            captured.PresentMode = _mode;
            captured.SupportedPresentModes = _supportedModes;
            captured.Generation = _generation;
            receipt.Frames.Add(captured);
            Console.WriteLine($"capture={captured.Phase} present={captured.Present} result={captured.DriverResult} "
                + $"extent={captured.Width}x{captured.Height} mode={captured.PresentMode} digest={captured.Digest}");
            _capture.Frame = null;
            if (!attempted)
                throw new InvalidOperationException("The captured frame did not reach the presentation queue.");
            if (captured.Present != "accepted")
                throw new VulkanResultException(VulkanResultRefusal.NativeCallFailed,
                    "The captured frame did not reach vkQueuePresentKHR successfully.")
                {
                    Call = "vkQueuePresentKHR",
                    ResultCode = captured.DriverResult,
                };
            Advance();
        }

        int steps = minimize ? Steps.Length : Steps.Length - 1;
        if (_step == steps)
        {
            SetOperation("close");
            window.Close();
            return;
        }

        if (minimize && _step == steps - 1 && _iconify < 2)
        {
            if (!frame.RenderSuppressed) return;
            _iconify = 2;
            receipt.Minimize = "observed";
            receipt.MinimizeObservation = new
            {
                width = window.FramebufferWidth,
                height = window.FramebufferHeight,
                renderSuppressed = frame.RenderSuppressed,
            };
            window.SetSilkIconified(false);
            return;
        }

        Step step = Steps[_step];
        if (frame.RenderSuppressed || window.FramebufferWidth != step.Width || window.FramebufferHeight != step.Height
            || _framebuffer.Width != step.Width || _framebuffer.Height != step.Height || !_source.SwapchainCopyable)
            return;

        if (!ReferenceEquals(_framebuffer, window.GpuDevice.SwapchainFramebuffer))
            throw new InvalidOperationException("The window changed its borrowed framebuffer identity.");
        bool vsync = window.GpuDevice switch
        {
            CppGpuWindowDevice native => (native.ReadPresentation().flags & (uint)KHAOZ_GPU_PRESENTATION_VSYNC) != 0,
            _ => window.GpuDevice.SyncToVerticalBlank,
        };
        var (count, _, mode, generation, supportedModes) = ObservePresent();
        if (vsync != step.Vsync || mode is null || generation == 0
            || (_step is >= 1 and <= 3 && generation <= _generation)) return;
        _capture.Phase = step.Phase;
        _capture.Vsync = vsync;
        (_before, _mode, _generation, _supportedModes) = (count, mode, generation, supportedModes);
    }

    void Advance()
    {
        ++_step;
        if (_step < (minimize ? Steps.Length : Steps.Length - 1))
            SetOperation(Steps[_step].Phase);
        switch (_step)
        {
            case 1: window.Resize(480, 360); break;
            case 2: window.Resize(320, 240); break;
            case 3: window.PresentMode = PresentMode.Immediate; break;
            case 4 when minimize:
                _iconify = 1;
                window.SetSilkIconified(true);
                break;
        }
    }

    void SetOperation(string operation)
    {
        Operation = operation;
        Console.WriteLine($"operation={Operation}");
    }

    (ulong Count, int? Result, int? Mode, ulong Generation, int[]? SupportedModes) ObservePresent()
    {
        if (window.GpuDevice is VulkanGpuDevice managed)
        {
            var (count, result, mode, generation) = managed.WindowPresent;
            return (count, result, mode, generation, managed.WindowSupportedPresentModes);
        }

        var snapshot = ((CppGpuWindowDevice)window.GpuDevice).ReadPresentationObservation();
        ReadOnlySpan<uint> supported = snapshot.supported_modes;
        int[]? modes = null;
        if (snapshot.supported_mode_count <= supported.Length)
        {
            modes = new int[snapshot.supported_mode_count];
            for (int i = 0; i < modes.Length; ++i) modes[i] = (int)supported[i];
        }
        return (snapshot.present_attempts, snapshot.present_result,
            snapshot.present_mode == uint.MaxValue ? null : (int)snapshot.present_mode, snapshot.legacy.generation, modes);
    }

    sealed record Step(string Phase, int Width, int Height, bool Vsync, Color Color);
}
