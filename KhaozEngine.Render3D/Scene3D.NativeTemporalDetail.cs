using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    readonly TemporalDetailAdmission _unheldDetail = new();
    NativeDetailRequest _preparedDetail;

    /// <summary>The settings and limits a view's history detail is admitted from.</summary>
    readonly record struct NativeDetailRequest(TemporalHistoryDetail Requested, bool Resolves, int Width, int Height,
        uint DeviceLimit, long PixelLimit, int ColorAttachments)
    {
        internal (TemporalHistoryDetail Mode, TemporalHistoryDetailFallback Reason) Latch(TemporalDetailAdmission admission) =>
            admission.Latch(Requested, Resolves, Width, Height, DeviceLimit, PixelLimit, ColorAttachments);
    }

    NativeDetailRequest CaptureDetailRequest()
    {
        var capabilities = _gd.Capabilities;
        return new(Post.Temporal.HistoryDetail, _frameResolves, _latchedDisplayWidth, _latchedDisplayHeight,
            capabilities.MaxRenderTexture2DDimension, Post.Temporal.HistoryDetailPixelLimit, capabilities.MaxColorAttachments);
    }

    // A latch at the recorded size keeps a held refusal. Any other latch would end the hold before its view records,
    // so it goes to an admission that never holds one.
    (TemporalHistoryDetail Mode, TemporalHistoryDetailFallback Reason) PacketTemporalDetail()
    {
        var request = CaptureDetailRequest();
        var recorded = LastTemporalDiagnostics;
        bool keepsHold = request.Requested == TemporalHistoryDetail.Fine && request.Resolves
            && (request.Width, request.Height) == (recorded.DisplayWidth, recorded.DisplayHeight);
        return request.Latch(keepsHold ? _temporalDetailAdmission : _unheldDetail);
    }

    void PublishNativeTemporalDetail(NativeSceneRenderer native)
    {
        (TemporalHistoryDetailInEffect, TemporalHistoryDetailFallback) = _preparedDetail.Latch(_temporalDetailAdmission);
        if (TemporalHistoryDetailInEffect != TemporalHistoryDetail.Fine) return;
        if (native.ReadHistoryDetailFailure() is not { } failure)
        {
            _temporalDetailAdmission.ConfirmFine();
            return;
        }
        (TemporalHistoryDetailInEffect, TemporalHistoryDetailFallback) =
            (TemporalHistoryDetail.Display, TemporalHistoryDetailFallback.CreationFailed);
        if (_temporalDetailAdmission.RefuseCreation(_preparedDetail.Width, _preparedDetail.Height))
            ReportHistoryDetailRefusal(failure);
    }

    void ReportHistoryDetailRefusal(NativeRendererException failure)
    {
        try
        {
            _shadowReconfigureLogger.Error(
                $"Fine temporal history at {_preparedDetail.Width} by {_preparedDetail.Height} failed ({failure.Message}). "
                + "Display stays in effect until the display size changes, Display is requested for a frame or the resolve stops.");
        }
        catch
        {
            // A caller-supplied clock can throw while reporting the refusal.
        }
    }
}
