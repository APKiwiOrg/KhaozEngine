using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Native.Interop.khaoz_render_quality_flags;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    bool _motionAtBegin, _viewRecordedThisFrame, _pendingNativeCut;
    int _packetDrawCount, _deliveredDrawCount;
    readonly NativeMotionRowTracker _rigidMotionRows = new();
    List<NativeRigidDraw>? _unpreparedRigid;
    Vector3 _preparedForward;
    long? _publishedTemporalFrame;

    // Managed fixes a frame's temporal state at its first render, so a native view that never records fixes nothing.
    bool SubmissionTemporalActive =>
        _nativeRenderer is null || _viewRecordedThisFrame ? TemporalActive : TemporalRequested;

    bool WritesPacket => _nativeRenderer is not null || _managedFramePacket is not null;

    void NotePacketMotion(in RigidInstanceDraw draw)
    {
        if (!draw.Motion.IsNone && !draw.ShadowOnly && WritesPacket)
            _rigidMotionRows.Note(_instances.Items.Count - 1, SubmissionTemporalActive);
    }

    void BeginPacketMotion()
    {
        if (!WritesPacket) return;
        _cameraCutRequested |= _pendingNativeCut;
        _pendingNativeCut = false;
        _preparedOriginCamera = null;
        _recordedFoliageCull = null;
        _viewRecordedThisFrame = false;
        _motionAtBegin = TemporalActive;
        _unpreparedRigid?.Clear();
        // Begin swaps all eligible submissions, even when the host skipped a prepared view or its record failed.
        if (_motionAtBegin && _rigidMotionRows.HasActive && _instances.Items.Count != _deliveredDrawCount)
        {
            var inactive = _rigidMotionRows.Inactive;
            using var queue = _instances.Read();
            for (int i = _rigidMotionRows.FirstActive; i < queue.Rows.Length; i++)
            {
                ref readonly var item = ref queue.Rows[i];
                if (item.Motion.IsNone || item.ShadowOnly || inactive.Contains(i)) continue;
                var draw = new RigidInstanceDraw(item.Mesh, item.Anchored?.Local ?? item.World) { Motion = item.Motion };
                (_unpreparedRigid ??= new()).Add(new(0, draw, item.Anchored?.Anchor));
            }
        }
        _rigidMotionRows.Clear();
        _packetDrawCount = _deliveredDrawCount = 0;
        BeginPacketSkinMotion();
    }

    void NotePacketDraws() =>
        (_packetDrawCount, _packetSkinCount) = (_instances.Items.Count, _skinnedInstances.Items.Count);

    void NotePacketDelivered() =>
        (_deliveredDrawCount, _deliveredSkinCount) = (_packetDrawCount, _packetSkinCount);

    khaoz_render_quality_flags TemporalQualityFlags()
    {
        if (!TemporalActive) return 0;
        var flags = KHAOZ_RENDER_QUALITY_MOTION;
        if (_frameResolves) flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
        if (_gd.Capabilities.MaxColorAttachments >= 5) flags |= KHAOZ_RENDER_QUALITY_MOTION_VISIBILITY;
        return flags;
    }

    // Only the view that resolved has a resolve to show. Managed draws nothing for these views on any other one.
    SceneDebugView PacketDebugView()
    {
        var view = _frameViewLatchedThisFrame ? _frameDebugView : _debugView;
        return view == SceneDebugView.MotionVectors || _resolveThisRender ? view : SceneDebugView.None;
    }

    khaoz_render_temporal_settings? CaptureTemporalPacket(in NativeDetailRequest request)
    {
        var aa = ResolvedAa();
        var temporal = Post.Temporal;
        _preparedForward = TemporalActive ? _packetForward : default;
        if (!TemporalActive && aa.Mode == AntiAliasingMode.None && temporal.Upscale == TemporalUpscale.Native &&
            request.Requested == TemporalHistoryDetail.Fine)
            return null;
        var (detail, fallback) = PacketTemporalDetail(in request);
        var ao = Post.AmbientOcclusion;
        bool hasAo = PacketAmbientOcclusion() == AmbientOcclusionStatus.Active;
        return new khaoz_render_temporal_settings()
        {
            active_at_begin = _motionAtBegin ? 1u : 0u,
            aa_mode = (uint)aa.Mode,
            ssaa_factor = aa.SsaaFactor,
            viewport_scale = Post.EffectiveViewportScale,
            upscale_ratio = Post.EffectiveUpscaleRatio,
            display_over_internal = _frameViewLatchedThisFrame ? _frameDisplayOverInternal : DisplayOverInternalRatio,
            cut_distance = temporal.CutDistanceMetres,
            turn_cut = TemporalActive && TurnPastThreshold(_preparedForward, _historyForward, temporal.CutAngleDegrees) ? 1u : 0u,
            preset = (uint)temporal.Upscale,
            history_detail = (uint)detail,
            detail_fallback = (uint)fallback,
            ao_radius = hasAo ? ao.RadiusMeters : 0,
            ao_strength = hasAo ? ao.Strength : 0,
            fused_transforms = NativeFrameMath.FusedTransforms,
        };
    }

    /// <summary>The motion target of the last recorded native view, empty when that view wrote no motion. For tests.</summary>
    internal MotionTargetReadback ReadNativeMotionTarget()
    {
        const uint kind = (uint)khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_MOTION_TARGET;
        var halves = new ushort[CopyNativeRecordedDiagnostics(kind, []) / sizeof(ushort)];
        if (halves.Length == 0) return new([], 0, 0);
        CopyNativeRecordedDiagnostics(kind, MemoryMarshal.AsBytes(halves.AsSpan()));
        var motion = new Vector2[halves.Length / 2];
        for (int i = 0; i < motion.Length; i++)
            motion[i] = new((float)BitConverter.UInt16BitsToHalf(halves[2 * i]), (float)BitConverter.UInt16BitsToHalf(halves[2 * i + 1]));
        if (motion.Length != _currentFrameView.Width * _currentFrameView.Height)
            throw new InvalidOperationException("A view of another size was prepared after the recorded one.");
        return new(motion, _currentFrameView.Width, _currentFrameView.Height);
    }

    void PublishNativeTemporalDiagnostics(NativeSceneRenderer native)
    {
        khaoz_render_temporal_diagnostics state = default;
        CopyNativeRecordedDiagnostics((uint)khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref state, 1)));
        _pendingNativeCut = false;
        _frameStats.AddInstanceUpload(state.motion_upload_bytes);
        if (_publishedTemporalFrame == state.frame_index) return;
        _publishedTemporalFrame = state.frame_index;
        _historyForward = _preparedForward;
        _historyView = _currentFrameView;
        PublishNativeTemporalDetail(native);
        ArmNativeTemporalCounts(in state);
        _lastTemporalDiagnostics = new(state.frame_index, (int)state.phase, new Vector2(state.jitter_x, state.jitter_y),
            (int)state.keyed_rigid, (int)state.keyed_skinned, (int)state.collisions, state.history_valid != 0, (TemporalResetReason)state.last_reset);
        _temporalSizesFrame = state.frame_index;
        (_temporalInternalWidth, _temporalInternalHeight) = (state.internal_width, state.internal_height);
        (_temporalDisplayWidth, _temporalDisplayHeight) = (state.display_width, state.display_height);
        _temporalPreset = (TemporalUpscale)state.preset;
        _temporalResolved = _resolveThisRender;
    }
}
