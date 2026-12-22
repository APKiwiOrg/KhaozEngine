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

sealed class WindowSmoke
{
    static readonly Color Red = new(1f, 0f, 0f, 1f);
    static readonly Color Blue = new(0f, 0f, 1f, 1f);
    static readonly Step[] TransitionSteps =
    [
        new("initial", 320, 240, true, Red),
        new("resized", 480, 360, true, Blue),
        new("restored", 320, 240, true, Red),
        new("immediate", 320, 240, false, Blue),
        new("unminimized", 320, 240, false, Red),
    ];
    readonly AppWindow _window;
    readonly SmokeReceipt _receipt;
    readonly WindowRecord _record;
    readonly Step[] _steps;
    readonly bool _minimize;
    readonly string _closing;
    readonly ClosingLoad? _load;
    readonly GenerationLedger? _ledger;
    readonly WindowCapture _capture = new();
    readonly IGpuSwapchainCapture _source;
    readonly IGpuFramebuffer _framebuffer;
    int _step;
    int _iconify;
    bool _settling;
    ulong _before;
    int? _mode;
    int[]? _supportedModes;
    ulong _generation;

    WindowSmoke(AppWindow window, SmokeReceipt receipt, WindowRecord record, Step[] steps, bool minimize, string closing)
    {
        (_window, _receipt, _record, _steps, _minimize, _closing) = (window, receipt, record, steps, minimize, closing);
        _source = (IGpuSwapchainCapture)window.GpuDevice;
        _framebuffer = window.GpuDevice.SwapchainFramebuffer
            ?? throw new InvalidOperationException("The device did not expose a swapchain framebuffer.");
        Operation = steps[0].Phase;
        if (record.WindowHost != "sdl") return;
        window.AddCaptureTap(_load = new(window.GpuDevice));
        // The default policy would hold an unfocused window to 15 Hz.
        window.BackgroundThrottle = window.BackgroundThrottle with { ThrottleWhenUnfocused = false };
        if (record != receipt || window.GpuDevice is not CppGpuWindowDevice cpp) return;
        var opened = cpp.ReadPresentation();
        _ledger = new(opened.generation, opened.presents, receipt.GenerationCosts = []);
    }

    internal static WindowSmoke Transitions(AppWindow window, SmokeReceipt receipt, bool minimize)
        => new(window, receipt, receipt, minimize ? TransitionSteps : TransitionSteps[..^1], minimize, "close");

    internal static WindowSmoke Successor(AppWindow window, SmokeReceipt receipt)
        => new(window, receipt, receipt.Successor!, [new("successor", 320, 240, true, Blue)], false, "successor");

    internal string Operation { get; private set; }

    internal IGpuFence? Run()
    {
        SetOperation(Operation);
        _source.SwapchainCopySourceRequested = true;
        _window.AddCaptureTap(_capture);
        _window.RendererInitializesSwapchain = true;
        _window.Run(Record, Prepare);
        bool submissionFinished = _load?.FrameFinished ?? false;
        if (_record.Frames.Count != _steps.Length)
            throw new InvalidOperationException("Window closed before every step reported a real present.");
        if (_load is null) return null;
        var closing = ObservePresent();
        _record.LastPresent = new(closing.Count - _before, closing.Result, submissionFinished);
        return _load.Submit();
    }

    void Record(Frame frame)
    {
        if (frame.RenderSuppressed) return;
        frame.Commands.SetFramebuffer(_framebuffer);
        frame.Commands.ClearColorTarget(0, _steps[Math.Min(_step, _steps.Length - 1)].Color);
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
            _record.Frames.Add(captured);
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
            _settling = _ledger is not null;
            if (_settling) _ledger!.Begin(captured.Phase, Presentation().presents);
            else Advance();
        }
        if (_settling)
        {
            var current = Presentation();
            if (!_ledger!.Settle(current.generation, current.presents)) return;
            _settling = false;
            Advance();
        }

        if (_step == _steps.Length)
        {
            if (_load is not null)
            {
                // A capped loop idles after the closing present, which would hide whether that call finished the frame.
                if (_window.FrameCap != FrameCap.Uncapped)
                {
                    _window.FrameCap = FrameCap.Uncapped;
                    return;
                }
                _load.WatchesFrame = true;
            }
            SetOperation(_closing);
            _before = ObservePresent().Count;
            _window.Close();
            return;
        }

        if (_minimize && _step == _steps.Length - 1 && _iconify < 2)
        {
            if (!frame.RenderSuppressed) return;
            _iconify = 2;
            _receipt.Minimize = "observed";
            _receipt.MinimizeObservation = new
            {
                width = _window.FramebufferWidth,
                height = _window.FramebufferHeight,
                renderSuppressed = frame.RenderSuppressed,
            };
            PlatformWindow.SetIconified(_window, false);
            return;
        }

        Step step = _steps[_step];
        if (frame.RenderSuppressed || _window.FramebufferWidth != step.Width || _window.FramebufferHeight != step.Height
            || _framebuffer.Width != step.Width || _framebuffer.Height != step.Height || !_source.SwapchainCopyable)
            return;

        if (!ReferenceEquals(_framebuffer, _window.GpuDevice.SwapchainFramebuffer))
            throw new InvalidOperationException("The window changed its borrowed framebuffer identity.");
        bool vsync = _window.GpuDevice switch
        {
            CppGpuWindowDevice native => (native.ReadPresentation().flags & (uint)KHAOZ_GPU_PRESENTATION_VSYNC) != 0,
            _ => _window.GpuDevice.SyncToVerticalBlank,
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
        if (++_step == _steps.Length) return;
        SetOperation(_steps[_step].Phase);
        // The boundary after the captured frame can already have made a generation that predates this change.
        _generation = ObservePresent().Generation;
        switch (_step)
        {
            case 1: _window.Resize(480, 360); break;
            case 2: _window.Resize(320, 240); break;
            case 3: _window.PresentMode = PresentMode.Immediate; break;
            case 4:
                _iconify = 1;
                PlatformWindow.SetIconified(_window, true);
                break;
        }
    }

    void SetOperation(string operation)
    {
        Operation = operation;
        Console.WriteLine($"operation={Operation}");
    }

    (ulong generation, ulong presents) Presentation()
    {
        var snapshot = ((CppGpuWindowDevice)_window.GpuDevice).ReadPresentation();
        return (snapshot.generation, snapshot.presents);
    }

    (ulong Count, int? Result, int? Mode, ulong Generation, int[]? SupportedModes) ObservePresent()
    {
        if (_window.GpuDevice is VulkanGpuDevice managed)
        {
            var (count, result, mode, generation) = managed.WindowPresent;
            return (count, result, mode, generation, managed.WindowSupportedPresentModes);
        }

        var snapshot = ((CppGpuWindowDevice)_window.GpuDevice).ReadPresentationObservation();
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
