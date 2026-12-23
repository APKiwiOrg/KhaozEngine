using System;
using System.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Probes.WindowSystem;
using KhaozEngine.Windowing;

namespace KhaozEngine.Probes.MetalWindow;

sealed record SettleObservation(string Phase, CocoaPresentationState VisibilityGateSample, CocoaWindowState Host,
    CocoaDrawableState Drawable, bool HandlerWaitExpired);

sealed record FrameObservation(string Phase, CocoaWindowState Host, int FramebufferWidth, int FramebufferHeight,
    ulong AcquisitionSequence, ulong? CandidateFrameSequence, CocoaDrawableState Drawable, CapturedPixels Capture);

sealed class MetalWindow : IDisposable
{
    enum Submission { Settle, Capture, Hold }

    readonly IGpuSwapchainCapture _source;
    readonly IGpuFramebuffer _framebuffer;

    internal AppWindow App { get; }
    internal CocoaWindowWitness Witness { get; }
    internal IGpuDevice Device => App.GpuDevice;
    internal bool Candidate => Device is CppMetalWindowDevice;

    internal MetalWindow(SmokeReceipt receipt, bool requireDebugDevice = true)
    {
        App = new("Metal window qualification", 320, 240, PresentMode.Vsync, FrameCap.Auto, GpuBackendKind.MetalNative);
        try
        {
            receipt.ActualProvider = App.GpuDevice switch
            {
                CppMetalWindowDevice => "cpp",
                MetalGpuDevice => "managed",
                _ => null
            };
            Require(App.BackendSelection.WasPinnedByEnvironment && App.Backend == GpuBackendKind.MetalNative &&
                receipt.ActualProvider == receipt.Provider && App.WindowHandleKind == GpuWindowKind.Cocoa,
                "The window did not open with the explicitly selected Cocoa Metal provider.");
            var opened = new WindowRoute(PlatformWindow.Host(App), PlatformWindow.Route(App));
            (receipt.WindowHost, receipt.WindowRoute) = opened;
            Require(opened.Serves(Program.RequestedHost, Candidate),
                $"The {receipt.Provider} provider opened on the {opened.Host} host by {opened.Route}.");
            _source = (IGpuSwapchainCapture)App.GpuDevice;
            _framebuffer = App.GpuDevice.SwapchainFramebuffer ?? throw new InvalidOperationException("Missing framebuffer.");
            Witness = new(App.PresentationHandle.Handle);
        }
        catch
        {
            App.Dispose();
            throw;
        }

        try
        {
            receipt.Gpu = Device.Capabilities.DeviceName;
            receipt.RegistryId = Witness.RegistryId;
            receipt.DeviceClass = Witness.DeviceClass;
            receipt.DebugDevice = receipt.DeviceClass?.Contains("Debug", StringComparison.Ordinal) == true;
            if (requireDebugDevice)
                Require(receipt.DebugDevice && receipt.RegistryId != 0, "The Cocoa layer did not use a Metal debug device.");
            if (receipt.Diagnostic?.CaptureRequested != false) _source.SwapchainCopySourceRequested = true;
            App.Show();
            App.RequestForeground();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal SettleObservation Settle(string phase)
    {
        CocoaPresentationState gate = default;
        CocoaDrawableState submitted = default;
        bool settled = TryUntil(() =>
        {
            gate = Witness.Presentation;
            if (!gate.QualifiesSettle) return false;
            if (TrySubmit(phase, Color.Black, Submission.Settle) is not { } frame) return false;
            submitted = frame.Drawable;
            return true;
        }, StepTimeout);
        if (!settled) throw new TimeoutException($"No settle drawable was presented before {phase} on a visible key window " +
            $"of the active app. The last sample was {gate}.");

        var drawable = ObserveHandler(out bool expired);
        Require(drawable.Serial == submitted.Serial && drawable.Drawable == submitted.Drawable && drawable.AtPresent.Sampled != 0,
            $"The settle drawable before {phase} was not observed at presentation.");
        return new(phase, gate, Witness.Window, drawable, expired);
    }

    internal CocoaDrawableState ObserveHandler(out bool expired)
    {
        var drawable = Witness.Drawable;
        ulong serial = drawable.Serial;
        expired = !TryUntil(() =>
        {
            drawable = Witness.Drawable;
            return serial != 0 && drawable.Serial == serial && drawable.Called != 0;
        }, TimeSpan.FromSeconds(1));
        return drawable;
    }

    internal FrameObservation Capture(string phase, Color color, string rgba, Action<CocoaDrawableState> observe)
    {
        (CapturedPixels? Pixels, CocoaDrawableState Drawable, ulong? Sequence) captured = default;
        Until(() =>
        {
            var rendered = TrySubmit(phase, color, Submission.Capture);
            if (rendered is not { } frame) return false;
            captured = (frame.Pixels!, frame.Drawable, frame.Sequence);
            return true;
        }, $"acquire and copy the {phase} drawable");

        var pixels = captured.Pixels ?? throw new InvalidOperationException("The capture produced no pixels.");
        observe(Witness.Drawable);
        var present = AwaitDrawable(captured.Drawable, frame => frame.Called != 0, $"presented callback for {phase}");
        observe(present);
        var width = App.FramebufferWidth;
        var height = App.FramebufferHeight;
        var host = Witness.Window;
        Require(present.MatchesPresentation && double.IsFinite(present.PresentedTime) && present.PresentedTime > 0,
            $"The compositor did not report a positive time for the {phase} drawable.");
        Require(host.Visible != 0 && host.ViewLive != 0 && host.LayerAttached != 0 &&
            width == (int)(host.PointWidth * host.Scale) && height == (int)(host.PointHeight * host.Scale) &&
            pixels.Width == width && pixels.Height == height &&
            present.Width == (ulong)width && present.Height == (ulong)height &&
            host.LayerWidth == width && host.LayerHeight == height, $"Cocoa and Metal extents disagree at {phase}.");
        Require(pixels.Uniform && pixels.Rgba == rgba, $"The {phase} capture has unexpected pixels.");
        return new(phase, host, width, height, present.Serial, captured.Sequence, present, pixels);
    }

    internal CocoaDrawableState PresentHeld()
    {
        CocoaDrawableState held = default;
        Until(() =>
        {
            var rendered = TrySubmit("held", new Color(0, 0, 1), Submission.Hold);
            if (rendered is not { } frame) return false;
            held = Witness.Drawable;
            Require(held.Serial == frame.Drawable.Serial && held.Held != 0 && held.Completed == 0 && held.Called == 0,
                "The identified present buffer did not enter the drawable hold.");
            return true;
        }, "acquire the drawable to hold through close");
        return held;
    }

    internal CocoaDrawableState AwaitDrawable(CocoaDrawableState expected, Predicate<CocoaDrawableState> condition,
        string operation)
    {
        CocoaDrawableState observed = default;
        Until(() =>
        {
            observed = Witness.Drawable;
            Require(observed.Serial == expected.Serial && observed.Drawable == expected.Drawable,
                $"The drawable changed while waiting to {operation}.");
            return condition(observed);
        }, operation);
        return observed;
    }

    (CapturedPixels? Pixels, CocoaDrawableState Drawable, ulong? Sequence)? TrySubmit(string phase, Color color, Submission purpose)
    {
        // The control consumes a drawable before applying a pending Retina move and capture request.
        bool settlingControl = purpose == Submission.Settle && !Candidate;
        if (!settlingControl && (Candidate || _framebuffer.Width != App.FramebufferWidth || _framebuffer.Height != App.FramebufferHeight))
            Device.Present();
        Witness.ClearDrawable();
        var sequence = (Device as CppMetalWindowDevice)?.ReadPresentation().sequence;
        using var commands = Device.Factory.CreateCommandList();
        BeginClear(commands, color);
        var drawable = Witness.Drawable;
        // The control's first texture is framebuffer-only. On the candidate a non-copyable target can be a fallback.
        if (drawable.Serial == 0 || (!settlingControl && !_source.SwapchainCopyable))
        {
            commands.End();
            commands.Dispose();
            Device.Present();
            return null;
        }
        Require(drawable.Width == _framebuffer.Width && drawable.Height == _framebuffer.Height,
            "The acquired drawable texture does not match the swapchain framebuffer.");

        if (purpose != Submission.Capture)
        {
            if (purpose == Submission.Hold)
                Require(Witness.HoldDrawable(control: !Candidate), "Could not hold the exact drawable's present buffer.");
            commands.End();
            Device.Submit(commands);
            Device.Present();
            return (null, drawable, sequence);
        }

        using var staging = Device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            _framebuffer.Width, _framebuffer.Height, _framebuffer.Outputs.Colour[0], GpuTextureUsage.Staging));
        using var fence = Device.Factory.CreateFence();
        _source.CopySwapchainColor(commands, staging);
        commands.End();
        Device.Submit(commands, fence);
        Device.Present();
        return (WindowCapture.ReadAfterSubmit(Device, staging, fence, phase, Device.SyncToVerticalBlank), drawable, sequence);
    }

    static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(10);

    internal void Until(Func<bool> condition, string operation)
    {
        if (!TryUntil(condition, StepTimeout))
            throw new TimeoutException($"Timed out waiting to {operation}.");
    }

    bool TryUntil(Func<bool> condition, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            App.ServiceWindow();
            CocoaWindowWitness.Pump();
            if (condition()) return true;
        } while (clock.Elapsed < timeout);
        return false;
    }

    internal void PresentDiagnosticFrame(Color color, bool first)
    {
        Witness.ClearDrawable();
        if (first && Candidate)
            Device.Present();
        using var commands = Device.Factory.CreateCommandList();
        BeginClear(commands, color);
        commands.End();
        Device.Submit(commands);
        Device.Present();
    }

    void BeginClear(IGpuCommandList commands, Color color)
    {
        commands.Begin();
        commands.SetFramebuffer(_framebuffer);
        commands.ClearColorTarget(0, color);
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal int FinishClose() => CocoaOwnerClose.Finish(App, () =>
    {
        App.ServiceWindow();
        CocoaWindowWitness.Pump();
    });

    public void Dispose()
    {
        Witness.ReleaseDrawable();
        try
        {
            if (Candidate) FinishClose();
            else App.Dispose();
        }
        finally { Witness.Dispose(); }
    }
}
