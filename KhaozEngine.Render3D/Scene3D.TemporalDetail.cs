using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    readonly TemporalDetailAdmission _temporalDetailAdmission = new();

    void UpdateTemporalDetail(IGpuCommandList cl)
    {
        if (_temporalHistory.DetailStore is not { } detail) return;
        using (ProfilePass(cl, "temporal.detail-store"))
            detail.Update(cl, _temporalHistory.WriteIndex);
        _frameStats.DrawCalls += 2;   // Fine classification and fine-grid copy
    }

    /// <summary>The history grid used by the last frame's first render. Fine is requested by default and takes effect
    /// when admitted and its targets are created. The value is Display before the first render and whenever Fine is
    /// unavailable or Display is requested. See <see cref="TemporalHistoryDetailFallback"/> for the reason.</summary>
    public TemporalHistoryDetail TemporalHistoryDetailInEffect { get; private set; }

    /// <summary>Why the last frame's first render used Display when Fine was requested. None before the first render.</summary>
    public TemporalHistoryDetailFallback TemporalHistoryDetailFallback { get; private set; }

    // Latching a different grid resets history through the frame key.
    void LatchTemporalDetail()
    {
        var requested = Post.Temporal.HistoryDetail;
        var capabilities = requested == TemporalHistoryDetail.Fine && _frameResolves ? _gd.Capabilities : default;
        (TemporalHistoryDetailInEffect, TemporalHistoryDetailFallback) = _temporalDetailAdmission.Latch(requested,
            _frameResolves, _latchedDisplayWidth, _latchedDisplayHeight, capabilities.MaxRenderTexture2DDimension,
            Post.Temporal.HistoryDetailPixelLimit, capabilities.MaxColorAttachments);
    }

    bool EnsureTemporalHistoryTargets(TemporalResolveRenderer resolve, int displayWidth, int displayHeight)
    {
        bool created = _temporalHistory.EnsureTargets(_gd, displayWidth, displayHeight, _res.Width, _res.Height, _retired,
            TemporalHistoryDetailInEffect);
        if (_temporalHistory.DetailStore is not null)
        {
            var failure = resolve.TryBindDetail(_temporalHistory, _retired);
            if (failure is null) return created;
            _temporalHistory.DropDetail(failure, _retired);
        }
        if (TemporalHistoryDetailInEffect == TemporalHistoryDetail.Fine)
        {
            resolve.ReleaseDetailStoresOnFallback(_retired);
            FallBackToDisplayHistory();
        }
        return created;
    }

    // The folded stores name the visibility history, which binding allocates, so their refusal arrives after the seam.
    void ConfirmTemporalDetailStores(TemporalResolveRenderer resolve, in TemporalResolveInputs inputs)
    {
        if (_temporalHistory.DetailStore is null) return;
        if (resolve.TakeDetailStoreFailure() is not { } failure)
        {
            _temporalDetailAdmission.ConfirmFine();
            return;
        }
        _temporalHistory.DropDetail(failure, _retired);
        FallBackToDisplayHistory();
        resolve.BindInputs(inputs, _temporalHistory, _retired);
    }

    void FallBackToDisplayHistory()
    {
        TemporalHistoryDetailInEffect = TemporalHistoryDetail.Display;
        TemporalHistoryDetailFallback = TemporalHistoryDetailFallback.CreationFailed;
        bool logRefusal = _temporalDetailAdmission.RefuseCreation(_latchedDisplayWidth, _latchedDisplayHeight);
        _historyKey = _historyKey with { HistoryDetail = TemporalHistoryDetail.Display };
        if (_temporalHistory.IsValid)
        {
            _temporalHistory.Invalidate(TemporalResetReason.HistoryDetail);
            _lastTemporalDiagnostics = _lastTemporalDiagnostics.WithHistoryReset(_temporalHistory.LastReset);
        }
        if (logRefusal)
        {
            var failure = _temporalHistory.DetailFailure!;
            _shadowReconfigureLogger.Error(
                $"Fine temporal history at {_latchedDisplayWidth} by {_latchedDisplayHeight} failed "
                + $"({failure.GetType().Name}: {failure.Message}). Display stays in effect until the display size changes, "
                + "Display is requested for a frame or the resolve stops.");
        }
    }
}
