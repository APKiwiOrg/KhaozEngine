using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    // A lost device stays lost, so once seen the native renderer draws nothing more and throws nothing for it.
    bool _deviceLost;

    // Pending changes reach the device here, the point shadow boundary on every frame.
    void ApplyDeviceChanges()
    {
        if (_deviceLost)
        {
            _nativeRenderer!.RequireLiveDevice();
            return;
        }
        try
        {
            ApplyPendingShadowLayout();
            ApplyPendingPointShadowLayout();
            ApplyMaterialAnisotropy();
        }
        catch (NativeRendererException refusal) when (TakeDeviceLoss(refusal)) { }
    }

    // A native scene's first standalone seal makes a command list, which a lost Vulkan device refuses.
    // With the loss known there is no work to wait for, so everything retired is released at once.
    void RetireAtBoundary()
    {
        if (_deviceLost) _retired.FlushAll();
        else _retired.BeginFrame();
    }

    void RecordNativeView(IGpuCommandList commands, int width, int height, IGpuFramebuffer target)
    {
        try
        {
            if (!TryRecordNativeFrame(commands, width, height, target, out var failure))
                throw failure.ToException();
        }
        catch (NativeRendererException refusal) when (TakeDeviceLoss(refusal))
        {
            _viewRecordedThisFrame = true;
        }
    }

    // The caller's faults keep their refusals, and the view counts as recorded so that a second one is a later view.
    void SkipNativeView(NativeSceneRenderer native, IGpuCommandList commands, int width, int height,
        IGpuFramebuffer target)
    {
        native.RequireOwnerThread();
        native.RequirePreparedViewport(_framePrepared, width, height);
        if (_viewRecordedThisFrame) RefuseLaterWater(native);
        native.RequireHostObjects(commands, target);
        native.RequireLiveDevice();
        LastFrameRenderer = RendererKind.Native;
        _viewRecordedThisFrame = true;
    }

    bool TakeDeviceLoss(Exception error)
    {
        if (error is not NativeRendererException refusal || !NativeRendererHandle.LossExplains(_gd, refusal))
            return false;
        _deviceLost = true;
        EmptyFrameResults();
        return true;
    }

    // No result may read as that of a frame that was not drawn. LastTemporalDiagnostics keeps its own frame index.
    void EmptyFrameResults()
    {
        _frameStats = default;
        _passTimingsMs = default;
        _drawnInstances = _culledInstances = _shadowOnlyInstances = 0;
        _drawnSkinnedInstances = _culledSkinnedInstances = 0;
        _shadowPassSkippedLastFrame = false;
        _lastShadowPassDiagnostics = default;
        _shadowCasterCandidateCount = 0;
        _nativeCascadeSpanCounts = default;
        PointShadowedLights = 0;
        PointLightClusters = default;
        LastFoliageStats = default;
        FoliageShadowDrawCalls = FoliagePointShadowDrawCalls = 0;
        _nativeWaterStats = default;
        WaterColumnLightDiagnostics = default;
        WaterVolumeClusters = default;
        WaterCausticDiagnostics = default;
        TemporalHistoryDetailInEffect = TemporalHistoryDetail.Display;
        TemporalHistoryDetailFallback = TemporalHistoryDetailFallback.None;
        EffectiveAmbientOcclusion = AmbientOcclusionStatus.Disabled;
        AmbientOcclusionFailure = null;
        _nativeAoBytes = 0;
    }
}
