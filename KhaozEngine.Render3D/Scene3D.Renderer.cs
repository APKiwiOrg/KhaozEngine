using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    readonly NativeSceneRenderer? _nativeRenderer;
    NativeFramePacketWriter? _managedFramePacket;
    khaoz_render_environment_settings _preparedNativeEnvironment;
    float _preparedCameraAspect;
    FrameView _preparedFrameView;
    IIsoCamera3D? _preparedOriginCamera;
    bool _preparedResolveThisRender;
    bool _preparedInternalChainKept;

    /// <summary>The renderer that last attempted recording, including a native refusal, or null before recording.</summary>
    public RendererKind? LastFrameRenderer { get; private set; }

    internal ulong? LastNativePacketDigest => _nativeRenderer?.LastPacketDigest;
    internal ulong? LastManagedPacketDigest { get; private set; }

    internal void EnableManagedFrameDigestCapture() => _managedFramePacket ??= new();

    internal ReadOnlySpan<byte> LastManagedFramePacket =>
        _managedFramePacket is { } packet ? packet.Packet : default;

    internal bool ReadNativeGradeAtlas(Span<byte> destination) =>
        _nativeRenderer?.Assets.ReadGradeAtlas(destination) ?? false;

    internal int CopyNativePackedImage(khaoz_render_image_kind kind, Span<byte> destination) =>
        (_nativeRenderer ?? throw new InvalidOperationException("Select the native renderer first."))
        .CopyPackedImage(kind, destination);

    internal int CopyNativeRecordedDiagnostics(uint kind, Span<byte> destination) =>
        (_nativeRenderer ?? throw new InvalidOperationException("Select the native renderer first."))
        .CopyRecordedDiagnostics(kind, destination);

    uint _transitionResetGeneration;

    void ResetScreenTransition()
    {
        _transitions.Reset();
        _transitionResetGeneration = unchecked(_transitionResetGeneration + 1);
    }

    NativeScreenEffects CaptureScreenEffects()
    {
        var sprites = CollectionsMarshal.AsSpan(_distortionSprites);
        var forward = sprites.IsEmpty ? default : ActiveCamera.Forward;
        return new NativeScreenEffects(sprites, _currentFrameView.ViewProjection, forward,
            ParticleSoftFade, DistortionQuality, ScreenTransition, _transitionResetGeneration);
    }

    NativeFrameViewInputs FramePacketInputs(int width, int height) =>
        new(0, 0, width, height, width, height, ActiveCamera.Eye, _cameraCutRequested, EffectTimeSeconds)
        {
            Temporal = CaptureTemporalPacket(),
            DebugView = _frameViewLatchedThisFrame ? _frameDebugView : _debugView,
            PreviousRigid = _unpreparedRigid,
            InactiveMotion = TemporalActive || _firstActiveMotionRow >= 0 ? InactiveMotionRows() : default,
        };

    void CaptureManagedFrameDigest(int width, int height)
    {
        if (_managedFramePacket is not { } packet) return;

        var inputs = FramePacketInputs(width, height);
        var (settings, features) = CaptureNativeFrameSettings(width, height);
        packet.Write(in _currentFrameView, in inputs, _instances.Items, CapturePacketVisibility(), in settings,
            features, CollectionsMarshal.AsSpan(_lineVerts), out ulong digest, CollectionsMarshal.AsSpan(_lights),
            CaptureNativePointClusterView(), CaptureScreenEffects());
        _packetDrawCount = _instances.Items.Count;
        LastManagedPacketDigest = digest;
    }

    internal void RenderInternal(IGpuCommandList commands, int width, int height, IGpuFramebuffer target)
    {
        if (_nativeRenderer is null)
        {
            LastFrameRenderer = RendererKind.Managed;
            RecordManagedFrame(commands, width, height, target);
            _profiling?.ThrowIfFailed();
            _transitions.NoteFrameRecorded(_res);
            _deliveredDrawCount = _packetDrawCount;
            return;
        }

        if (!TryRecordNativeFrame(commands, width, height, target, out var failure))
            throw failure.ToException();
    }

    void PrepareNativeFrame(NativeSceneRenderer native, int width, int height)
    {
        native.RequireOwnerThread();
        if (_framePrepared && !_nativeRecorded)
        {
            native.RequirePreparedViewport(_framePrepared, width, height);
            return;
        }

        RequireClosedForPreparation();
        bool first = !_frameViewLatchedThisFrame;
        _framePrepared = false;
        _preparedOriginCamera = null;
        float savedAspect = Camera.AspectRatio;
        float proposedAspect = (float)width / height;
        IIsoCamera3D preparedCamera = ActiveCamera;
        IRenderOriginAware? preparedOriginCamera = preparedCamera as IRenderOriginAware;
        Vector3 savedCameraOrigin = preparedOriginCamera?.RenderOrigin ?? default;
        IRenderOriginAware? savedLastOriginCamera = _lastOriginCamera;
        FrameView savedFrameView = _currentFrameView;
        bool savedFrameResolves = _frameResolves;
        bool savedResolveThisRender = _resolveThisRender;
        bool savedInternalChainKept = _internalChainKept;
        int savedLatchedDisplayWidth = _latchedDisplayWidth;
        int savedLatchedDisplayHeight = _latchedDisplayHeight;
        bool savedFrameHasDisplayArea = _frameHasDisplayArea;
        bool prepared = false;
        try
        {
            LatchResolveForRender();
            var (internalWidth, internalHeight) = ComputeTargetSize(Post, width, height);
            Camera.AspectRatio = proposedAspect;
            LatchFrameViewAtSize(width, height, internalWidth, internalHeight);
            var inputs = FramePacketInputs(width, height);
            var (settings, features) = CaptureNativeFrameSettings(width, height);
            var visibility = CapturePacketVisibility();
            var clusters = CaptureNativePointClusterView();
            var effects = CaptureScreenEffects();
            var look = PacketGradeLook;
            native.Assets.PrepareGradeLook(look?.PacketKey ?? 0, look, _retired);
            native.Prepare(in _currentFrameView, in inputs, _instances.Items, visibility, in settings,
                features, CollectionsMarshal.AsSpan(_lineVerts), CollectionsMarshal.AsSpan(_lights),
                clusters, effects);
            _preparedNativeEnvironment = settings.Environment;
            _preparedCameraAspect = proposedAspect;
            _preparedFrameView = _currentFrameView;
            _preparedOriginCamera = preparedOriginCamera is not null ? preparedCamera : null;
            _preparedResolveThisRender = _resolveThisRender;
            _preparedInternalChainKept = _internalChainKept;
            prepared = true;
        }
        catch
        {
            _frameResolves = savedFrameResolves;
            _resolveThisRender = savedResolveThisRender;
            _internalChainKept = savedInternalChainKept;
            _latchedDisplayWidth = savedLatchedDisplayWidth;
            _latchedDisplayHeight = savedLatchedDisplayHeight;
            _frameHasDisplayArea = savedFrameHasDisplayArea;
            if (first) ReleaseFrameViewLatch();
            throw;
        }
        finally
        {
            // Keep managed first-preparation sizing for Camera.AspectRatio while restoring later views
            // and every view's RenderOrigin until recording succeeds.
            if (!prepared || !first)
            {
                Camera.AspectRatio = savedAspect;
                _currentFrameView = savedFrameView;
                _resolveThisRender = savedResolveThisRender;
                _internalChainKept = savedInternalChainKept;
            }
            if (preparedOriginCamera is not null) preparedOriginCamera.RenderOrigin = savedCameraOrigin;
            _lastOriginCamera = savedLastOriginCamera;
        }
        if (first)
        {
            _pendingNativeCut = _cameraCutRequested;
            _cameraCutRequested = false;
        }
        _packetDrawCount = _instances.Items.Count;
        _nativeRecorded = false;
        _framePrepared = true;
    }

    internal bool TryRecordNativeFrame(IGpuCommandList commands, int width, int height, IGpuFramebuffer target,
        out NativeRenderFailure failure)
    {
        NativeSceneRenderer native = _nativeRenderer ?? throw new InvalidOperationException("Select the native renderer first.");
        native.RequireOwnerThread();
        native.RequirePreparedViewport(_framePrepared, width, height);
        LastFrameRenderer = RendererKind.Native;
        failure = native.Record(commands, target, _retired);
        if (failure.Status != 0) return false;
        Camera.AspectRatio = _preparedCameraAspect;
        _currentFrameView = _preparedFrameView;
        _resolveThisRender = _preparedResolveThisRender;
        _internalChainKept = _preparedInternalChainKept;
        if (_preparedOriginCamera is not null) ApplyOriginToCamera(_preparedOriginCamera);
        _nativeRecorded = _viewRecordedThisFrame = true;
        _deliveredDrawCount = _packetDrawCount;
        NativeEnvironmentPacket.PublishLighting(Post, in _preparedNativeEnvironment);
        PublishNativeFrameStats(failure.RecordResults);
        return true;
    }

    void PublishNativeFrameStats(in khaoz_render_record_results result)
    {
        _frameStats = new RenderFrameStats
        {
            DrawCalls = (int)result.scene_draw_count,
            Instances = (int)result.drawn_rigid_instance_count,
            Triangles = (long)result.rigid_triangle_count,
        };
        _frameStats.AddInstanceUpload(result.rigid_instance_upload_bytes);
        PublishNativeTemporalDiagnostics();
        _drawnInstances = (int)result.visible_rigid_instance_count;
        _culledInstances = (int)result.culled_rigid_instance_count;
        _shadowOnlyInstances = (int)result.shadow_only_rigid_instance_count;
        _drawnSkinnedInstances = 0;
        _culledSkinnedInstances = 0;
        LastFoliageStats = new(_foliagePatchTests, 0, 0, 0, 0);
        PublishNativeShadowDiagnostics();
        PublishNativePointShadowDiagnostics();
        PublishNativePointLightDiagnostics();
        WaterVolumeClusters = default;
    }
}
