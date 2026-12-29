using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Primitives;
using static KhaozEngine.Probes.MetalWindow.MetalWindow;

namespace KhaozEngine.Probes.MetalWindow;

sealed class MetalWindowScenarios(SmokeReceipt receipt, Action<string> checkpoint)
{
    internal void RetinaResize()
    {
        checkpoint("open-retina");
        using var window = new MetalWindow(receipt);
        if (window.Witness.Window.Scale <= 1)
            Require(window.Witness.MoveToScale(retina: true), "A Retina display is required for this scenario.");
        window.Until(() => window.Witness.Window.Scale > 1, "move the window onto a Retina display");
        var initial = FirstCapture(window, "first-visible", new Color(1, 0, 0), "ff0000ff");

        checkpoint("resize");
        window.App.Resize(512, 352);
        window.Until(() => window.App.WindowWidth == 512 && window.App.WindowHeight == 352 &&
            window.App.FramebufferWidth != initial.FramebufferWidth, "receive the Retina resize");
        var resized = Capture(window, "resized", new Color(0, 1, 0), "00ff00ff");
        Require(resized.Host.Scale == initial.Host.Scale, "Resize moved the window off the Retina display.");
        RequireAdvanced(initial, resized);

        checkpoint("move-to-other-scale");
        if (!window.Witness.MoveToScale(retina: false))
        {
            receipt.BackingTransition = "no-display-with-a-different-backing-scale";
            return;
        }

        window.Until(() => window.Witness.Window.Scale != resized.Host.Scale &&
            window.App.FramebufferWidth != resized.FramebufferWidth, "receive the backing-scale change");
        var moved = Capture(window, "backing-scale-changed", new Color(0, 0, 1), "0000ffff");
        Require(moved.Host.PointWidth == resized.Host.PointWidth && moved.Host.PointHeight == resized.Host.PointHeight,
            "The backing-scale step must preserve the content size in points.");
        RequireAdvanced(resized, moved);
        receipt.BackingTransition = "observed";
    }

    internal void InFlightClose()
    {
        checkpoint("open-before-close");
        using (var window = new MetalWindow(receipt))
        {
            FirstCapture(window, "before-close", new Color(1, 0, 0), "ff0000ff");
            checkpoint("hold-matched-present");
            var held = window.PresentHeld();
            receipt.Close.Add(new { Attempt = "admitted-present", Drawable = held, Host = window.Witness.Window });
            checkpoint("close-with-drawable-outstanding");
            if (window.Candidate) CloseCandidate(window, held);
            else CloseControl(window, held);
        }
        checkpoint("open-after-close");
        using var reopened = new MetalWindow(receipt);
        FirstCapture(reopened, "after-reopen", new Color(0, 1, 0), "00ff00ff");
    }

    void CloseCandidate(MetalWindow window, CocoaDrawableState held)
    {
        MetalPresentationException? retry = null;
        try { window.App.Dispose(); }
        catch (MetalPresentationException refusal) when (refusal.Reason == MetalPresentationRefusal.CloseInconclusive)
        {
            retry = refusal;
        }

        var host = window.Witness.Window;
        var pending = window.Witness.Drawable;
        bool admissionClosed = false;
        if (retry is not null)
        {
            try { window.Device.Present(); }
            catch (GpuResourceOwnershipDisposedException refusal) when (
                refusal.Reason == GpuResourceOwnershipRefusal.NativeHandleReleased)
            {
                admissionClosed = true;
            }
        }
        receipt.Close.Add(new
        {
            Attempt = "owner-dispose", Outcome = retry?.Reason.ToString() ?? "definitive",
            NativeOperation = retry?.NativeOperation, AdmissionClosed = admissionClosed, Host = host, Drawable = pending
        });
        checkpoint("release-and-retire-held-drawable");
        Require(retry is { Reason: MetalPresentationRefusal.CloseInconclusive, NativeOperation: "MTLCommandBuffer.presentCompletion" } &&
            admissionClosed && !window.App.IsDisposed && host.HasLiveAttachment && host.Visible != 0 &&
            pending.Serial == held.Serial && pending.Drawable == held.Drawable && pending.Completed == 0,
            "Close must pause with admission stopped and with the visible host and its layer still attached to the pending drawable.");

        window.Witness.ReleaseDrawable();
        CocoaWindowState retirementHost = default;
        var retired = window.AwaitDrawable(held, frame =>
        {
            retirementHost = window.Witness.Window;
            Require(retirementHost.HasLiveAttachment && !window.App.IsDisposed,
                "The live Cocoa host or its layer attachment was lost before the held drawable retired.");
            return frame.Retired;
        }, "retire the exact held drawable");
        receipt.Close.Add(new { Attempt = "retired", Drawable = retired, Host = retirementHost });
        checkpoint("retry-owner-dispose");
        Require(window.Witness.Window.HasLiveAttachment, "The live Cocoa attachment was lost before owner retry.");
        int attempts = window.FinishClose();
        var closed = window.Witness.Window;
        receipt.Close.Add(new { Attempt = "owner-retry", Outcome = "definitive", Attempts = attempts, Host = closed });
        Require(window.App.IsDisposed && closed.LayerAttached == 0, "Owner retry did not detach the engine-created layer.");
    }

    void CloseControl(MetalWindow window, CocoaDrawableState held)
    {
        window.App.Dispose();
        bool admissionClosed = false;
        try { window.Device.Present(); }
        catch (ObjectDisposedException) { admissionClosed = true; }
        var drain = window.Witness.ControlDrain;
        var closed = window.Witness.Window;
        receipt.Close.Add(new { Attempt = "owner-dispose", Outcome = "definitive", AdmissionClosed = admissionClosed, Host = closed });
        bool qualified = drain.KeptHostThroughRetirement(held);
        receipt.Close.Add(new { Attempt = "control-retirement", Outcome = qualified ? "qualified" : "unqualified", Drain = drain });
        checkpoint("control-retirement");
        Require(window.App.IsDisposed && admissionClosed && closed.Visible == 0 && closed.LayerAttached != 0,
            "Control disposal did not stop admission, close the window and leave the view's layer installed.");
        Require(qualified, "The blocking control drain ended without proof of matching drawable retirement under a live Cocoa attachment.");
    }

    FrameObservation FirstCapture(MetalWindow window, string phase, Color color, string rgba)
    {
        checkpoint($"settle-{phase}");
        receipt.Settles.Add(window.Settle(phase));
        return Capture(window, phase, color, rgba);
    }

    FrameObservation Capture(MetalWindow window, string phase, Color color, string rgba)
    {
        checkpoint(phase);
        var frame = window.Capture(phase, color, rgba, drawable =>
        {
            receipt.LastObservedDrawable = drawable;
            checkpoint(phase);
        });
        receipt.Frames.Add(frame);
        return frame;
    }

    static void RequireAdvanced(FrameObservation before, FrameObservation after)
    {
        Require(after.AcquisitionSequence > before.AcquisitionSequence &&
            (before.CandidateFrameSequence is null || after.CandidateFrameSequence > before.CandidateFrameSequence),
            $"The {after.Phase} frame did not advance presentation.");
    }
}
