using System;
using KhaozEngine.Primitives;

namespace KhaozEngine.Probes.MetalWindow;

sealed record PresentTimeFrame(int Frame, CocoaDrawableState Drawable, bool HandlerWaitExpired, string? Error);

static class MetalPresentTimes
{
    internal static void Run(SmokeReceipt receipt, Action<string> checkpoint)
    {
        checkpoint("open-present-times");
        var window = new MetalWindow(receipt, requireDebugDevice: false);
        try
        {
            checkpoint("wait-for-occlusion-visible-window-on-screen");
            window.Until(() =>
            {
                var sample = window.Witness.Presentation;
                receipt.VisibilityGateSample = sample;
                return sample.CanObservePresentation;
            }, "show the diagnostic Cocoa window on a screen with its occlusion-visible bit set");
            for (int frame = 1; frame <= 12; frame++)
            {
                string? error = null;
                try { window.PresentDiagnosticFrame(new Color(1, 0, 0), first: frame == 1); }
                catch (Exception failure) { error = failure.ToString(); }
                receipt.LayerConfiguration ??= window.Witness.LayerConfiguration;
                var drawable = window.Witness.Drawable;
                ulong serial = drawable.Serial;
                bool handlerRan = window.TryUntil(() =>
                {
                    drawable = window.Witness.Drawable;
                    return serial != 0 && drawable.Serial == serial && drawable.Called != 0;
                }, TimeSpan.FromSeconds(1));
                receipt.PresentTimes.Add(new(frame, drawable, !handlerRan, error));
                checkpoint($"observed-present-{frame}");
            }
        }
        finally
        {
            try { window.Dispose(); }
            catch (Exception failure) { receipt.DiagnosticCloseError = failure.ToString(); }
        }
    }
}
