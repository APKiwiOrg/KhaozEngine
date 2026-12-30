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

    internal RendererKind SelectedRenderer => _nativeRenderer is null ? RendererKind.Managed : RendererKind.Native;
    NativeFramePacketWriter? _managedFramePacket;
    khaoz_render_environment_settings _preparedNativeEnvironment;
    IIsoCamera3D? _preparedOriginCamera;

    // A camera is caller code and can change the scene when it is asked, so a packet takes one answer from it.
    Vector3 _packetEye, _packetForward;
    khaoz_render_transition_settings? _packetTransition;

    /// <summary>The renderer that last attempted recording, including a native refusal, or null before recording.</summary>
    internal RendererKind? LastFrameRenderer { get; private set; }

    internal ulong? LastNativePacketDigest => _nativeRenderer?.LastPacketDigest;
    ulong? _lastManagedPacketDigest;
    internal ulong? LastManagedPacketDigest => ManagedOnly()._lastManagedPacketDigest;

    internal void EnableManagedFrameDigestCapture() => ManagedOnly()._managedFramePacket ??= new();

    internal ReadOnlySpan<byte> LastManagedFramePacket =>
        ManagedOnly()._managedFramePacket is { } packet ? packet.Packet : default;

    internal ReadOnlySpan<byte> LastNativeFramePacket => _nativeRenderer is { } native ? native.LastPacket : default;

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
        if (_nativeRenderer is null) _transitions.Reset();
        _transitionResetGeneration = unchecked(_transitionResetGeneration + 1);
    }

    // The camera and the transition are caller code that can change the scene, so a packet asks each once and first.
    void LatchPacketAnswers(IIsoCamera3D camera)
    {
        (_packetEye, _packetForward) = (camera.Eye, camera.Forward);
        _packetTransition = NativeScreenEffects.Ask(ScreenTransition, _transitionResetGeneration);
    }

    NativeScreenEffects CaptureScreenEffects()
    {
        var sprites = CollectionsMarshal.AsSpan(_distortionSprites);
        return new NativeScreenEffects(sprites, _currentFrameView.ViewProjection, sprites.IsEmpty ? default : _packetForward,
            ParticleSoftFade, DistortionQuality, in _packetTransition);
    }

    NativeFrameViewInputs FramePacketInputs(int width, int height, in NativeDetailRequest detail) =>
        new(0, 0, width, height, width, height, _packetEye, _cameraCutRequested, EffectTimeSeconds)
        {
            Temporal = CaptureTemporalPacket(in detail),
            TemporalResolve = CaptureTemporalResolvePacket(width, height),
            DebugView = PacketDebugView(),
            PreviousRigid = _unpreparedRigid,
            InactiveMotion = TemporalActive || _rigidMotionRows.HasActive ? _rigidMotionRows.Inactive : default,
            Skins = CapturePacketSkins(),
            MissedSkins = _missedSkins,
            Highlights = CapturePacketHighlights(width, height),
            Foliage = CapturePacketFoliage(),
            CpuSkinning = !UseGpuSkinning,
        };

    void CaptureManagedFrameDigest(int width, int height)
    {
        if (_managedFramePacket is not { } packet) return;

        var inputs = FramePacketInputs(width, height, CaptureDetailRequest());
        var (settings, features) = CaptureNativeFrameSettings(width, height);
        var water = CaptureNativeWater(in settings);
        using (var queue = _instances.Read())
            packet.Write(in _currentFrameView, in inputs,
                new NativeRigidRows(queue.Rows, CapturePacketVisibility(), inputs.InactiveMotion), in settings, features,
                CollectionsMarshal.AsSpan(_lineVerts), CollectionsMarshal.AsSpan(_lights),
                CaptureNativePointClusterView(water.DimsReceivers), CaptureScreenEffects(), CaptureGroundDecals(), water, CaptureNativeEffects());
        NotePacketDraws();
        _lastManagedPacketDigest = packet.ComputeDigest();
    }

    internal void RenderInternal(IGpuCommandList commands, int width, int height, IGpuFramebuffer target)
    {
        if (_nativeRenderer is null)
        {
            LastFrameRenderer = RendererKind.Managed;
            RecordManagedFrame(commands, width, height, target);
            _profiling?.ThrowIfFailed();
            _transitions.NoteFrameRecorded(_res);
            NotePacketDelivered();
            return;
        }

        if (_deviceLost) SkipNativeView(_nativeRenderer, commands, width, height, target);
        else RecordNativeView(commands, width, height, target);
        _profiling?.ThrowIfFailed();
    }

    void PrepareNativeFrame(NativeSceneRenderer native, int width, int height)
    {
        native.RequireOwnerThread();
        if (_deviceLost) native.RequireLiveDevice();
        if (_viewRecordedThisFrame)
        {
            native.NoteViewport(width, height);
            return;
        }
        if (_framePrepared)
        {
            native.RequirePreparedViewport(_framePrepared, width, height);
            return;
        }

        RequireClosedForPreparation();
        if (!_deviceLost)
        {
            var saved = new NativeViewState(this, ActiveCamera);
            try
            {
                CaptureNativeView(native, width, height, in saved, first: true);
                HarvestNativeTemporalCounts(native);
            }
            catch (Exception error)
            {
                _cameraCutRequested |= _pendingNativeCut;
                _pendingNativeCut = false;
                saved.Restore(this);
                native.Assets.ReportFailures();
                if (!TakeDeviceLoss(error)) throw;
            }
        }
        if (_deviceLost)
        {
            // Game code projects through this camera whether or not the scene draws.
            Camera.AspectRatio = (float)width / height;
            native.NoteViewport(width, height);
        }
        _framePrepared = true;
    }

    void CaptureNativeView(NativeSceneRenderer native, int width, int height, in NativeViewState saved, bool first)
    {
        if (!first) RefuseLaterWater(native);
        IIsoCamera3D camera = ActiveCamera;
        LatchResolveForRender();
        var (internalWidth, internalHeight) = ComputeTargetSize(Post, width, height);
        Camera.AspectRatio = (float)width / height;
        LatchFrameViewAtSize(width, height, internalWidth, internalHeight);
        ConfigureNativeAmbientOcclusion();
        var detail = CaptureDetailRequest();
        var inputs = FramePacketInputs(width, height, in detail);
        // A cut that is requested from here on belongs to the next frame.
        if (first) (_pendingNativeCut, _cameraCutRequested) = (_cameraCutRequested, false);
        var look = PacketGradeLook;
        var (settings, features) = CaptureNativeFrameSettings(width, height);
        var visibility = CapturePacketVisibility();
        var effects = CaptureScreenEffects();
        var decals = CaptureGroundDecals();
        ValidateWaterColumnInputs();
        ValidateNativeWaterOptics();
        var water = CaptureNativeWater(in settings);
        PrepareNativeFoliage(native, inputs.Foliage);
        PrepareNativeWaterFields(native, in water);
        native.Assets.PrepareGradeLook(look?.PacketKey ?? 0, look, _retired);
        native.Assets.PrepareInteriorField(_viewInteriorCut, _retired);
        var debugEffects = CaptureNativeEffects();
        using (var queue = _instances.Read())
            native.Write(in _currentFrameView, in inputs,
                new NativeRigidRows(queue.Rows, visibility, inputs.InactiveMotion), in settings, features,
                CollectionsMarshal.AsSpan(_lineVerts), CollectionsMarshal.AsSpan(_lights),
                CaptureNativePointClusterView(water.DimsReceivers), effects, decals, water, debugEffects);
        NotePacketDraws();
        native.Assets.ReportFailures();
        // Managed pushes the origin onto the camera only while drawing, so a first view hands it back. The packet is
        // written by then, because the setter can change the scene, and native has not claimed it, because it can throw.
        if (first) saved.ReturnOrigin(this);
        native.Prepare(in inputs, water, debugEffects.Particles.Length);
        _preparedNativeEnvironment = settings.Environment;
        if (!first) return;
        _preparedOriginCamera = camera is IRenderOriginAware ? camera : null;
        _preparedDetail = detail;
        _preparedCounts = inputs.TemporalResolve is { counts_requested: not 0 };
    }

    internal bool TryRecordNativeFrame(IGpuCommandList commands, int width, int height, IGpuFramebuffer target,
        out NativeRenderFailure failure)
    {
        NativeSceneRenderer native = _nativeRenderer ?? throw new InvalidOperationException("Select the native renderer first.");
        native.RequireOwnerThread();
        native.RequirePreparedViewport(_framePrepared, width, height);
        LastFrameRenderer = RendererKind.Native;
        bool later = _viewRecordedThisFrame;
        bool measureTiming;
        var saved = new NativeViewState(this, later ? ActiveCamera : _preparedOriginCamera);
        try
        {
            if (later) CaptureNativeView(native, width, height, in saved, first: false);
            else
            {
                RequireLiveWaterOptics();
                Camera.AspectRatio = (float)width / height;
                if (_preparedOriginCamera is not null) ApplyOriginToCamera(_preparedOriginCamera);
            }
            measureTiming = EnableTiming;
            failure = native.Record(commands, target, _retired, measureTiming);
        }
        catch
        {
            saved.Restore(this);
            native.Assets.ReportFailures();
            throw;
        }
        if (failure.Status != 0)
        {
            saved.Restore(this);
            return false;
        }
        _viewRecordedThisFrame = true;
        PublishNativeBillboardBasis();
        NotePacketDelivered();
        NativeEnvironmentPacket.PublishLighting(Post, in _preparedNativeEnvironment);
        PublishNativeAmbientOcclusionRefusal(native);
        PublishNativeFrameStats(native, failure.RecordResults);
        if (measureTiming)
        {
            var time = failure.RecordResults.pass_timings;
            const double nsPerMs = 1_000_000d;
            _passTimingsMs = new((float)(time.shadow_depth_ns / nsPerMs), (float)(time.model_ns / nsPerMs),
                (float)(time.transparents_ns / nsPerMs), (float)LastWaterStats.OceanStallMs, (float)(time.post_ns / nsPerMs));
        }
        return true;
    }

    void PublishNativeFrameStats(NativeSceneRenderer native, in khaoz_render_record_results result)
    {
        _frameStats = new RenderFrameStats
        {
            DrawCalls = (int)result.scene_draw_count,
            Instances = (int)(result.drawn_rigid_instance_count + result.drawn_skinned_instance_count) + native.PreparedParticles,
            Triangles = (long)(result.rigid_triangle_count + result.skinned_triangle_count),
        };
        _frameStats.AddInstanceUpload(result.rigid_instance_upload_bytes);
        _frameStats.AddSkinnedUniformUpload(result.skinned_upload_bytes);
        _frameStats.AddSkinnedUpload((long)result.skinned_stream_upload_bytes);
        PublishNativeTemporalDiagnostics(native);
        _drawnInstances = (int)result.visible_rigid_instance_count;
        _culledInstances = (int)result.culled_rigid_instance_count;
        _shadowOnlyInstances = (int)result.shadow_only_rigid_instance_count;
        (_drawnSkinnedInstances, _culledSkinnedInstances) = native.PreparedSkins;
        PublishNativeFoliage(native);
        PublishNativeShadowDiagnostics();
        PublishNativePointShadowDiagnostics();
        PublishNativePointLightDiagnostics();
        PublishNativeWaterStats(native);
        PublishNativeWaterVolumes(native);
        PublishNativeWaterCaustics(native);
    }
}
