using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Native.Interop.khaoz_render_quality_flags;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    bool _motionAtBegin, _nativeRecorded, _viewRecordedThisFrame, _pendingNativeCut;
    int _packetDrawCount, _deliveredDrawCount;
    int _firstActiveMotionRow = -1;
    HashSet<int>? _lateInactiveMotionRows;
    List<NativeRigidDraw>? _unpreparedRigid;
    Vector3 _preparedForward;
    long? _publishedTemporalFrame;

    // Managed fixes a frame's temporal state at its first render, so a native view that never records fixes nothing.
    bool SubmissionTemporalActive =>
        _nativeRenderer is null || _viewRecordedThisFrame ? TemporalActive : TemporalRequested;

    // A preparation that fails fixes nothing, so its retry is the frame's first view and consumes the cut request once.
    void ReleaseFrameViewLatch()
    {
        _frameViewLatchedThisFrame = false;
        _frameTemporalActive = false;
        _framePhaseCount = TemporalJitter.NativePhaseCount;
        _frameDisplayOverInternal = 1f;
        _frameDebugView = SceneDebugView.None;
    }

    NativeInactiveMotionRows InactiveMotionRows() =>
        new(_firstActiveMotionRow < 0 ? int.MaxValue : _firstActiveMotionRow, _lateInactiveMotionRows);

    void NotePacketMotion(in RigidInstanceDraw draw)
    {
        if (draw.Motion.IsNone || draw.ShadowOnly || (_nativeRenderer is null && _managedFramePacket is null)) return;
        int row = _instances.Items.Count - 1;
        if (!SubmissionTemporalActive)
        {
            if (_firstActiveMotionRow >= 0) (_lateInactiveMotionRows ??= new()).Add(row);
        }
        else if (_firstActiveMotionRow < 0) _firstActiveMotionRow = row;
    }

    void BeginPacketMotion()
    {
        if (_nativeRenderer is null && _managedFramePacket is null) return;
        _cameraCutRequested |= _pendingNativeCut;
        _pendingNativeCut = false;
        _preparedOriginCamera = null;
        _nativeRecorded = _viewRecordedThisFrame = false;
        _motionAtBegin = TemporalActive;
        _unpreparedRigid?.Clear();
        var items = _instances.Items;
        // Begin swaps all eligible submissions, even when the host skipped a prepared view or its record failed.
        if (_motionAtBegin && _firstActiveMotionRow >= 0 && items.Count != _deliveredDrawCount)
        {
            var inactive = InactiveMotionRows();
            for (int i = _firstActiveMotionRow; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Motion.IsNone || item.ShadowOnly || inactive.Contains(i)) continue;
                var draw = new RigidInstanceDraw(item.Mesh, item.Anchored?.Local ?? item.World) { Motion = item.Motion };
                (_unpreparedRigid ??= new()).Add(new(0, draw, item.Anchored?.Anchor));
            }
        }
        _lateInactiveMotionRows?.Clear();
        _firstActiveMotionRow = -1;
        _packetDrawCount = _deliveredDrawCount = 0;
    }

    khaoz_render_quality_flags TemporalQualityFlags()
    {
        if (!TemporalActive) return 0;
        var flags = KHAOZ_RENDER_QUALITY_MOTION;
        if (_frameResolves) flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
        if (_gd.Capabilities.MaxColorAttachments >= 5) flags |= KHAOZ_RENDER_QUALITY_MOTION_VISIBILITY;
        return flags;
    }

    khaoz_render_temporal_settings? CaptureTemporalPacket()
    {
        var aa = ResolvedAa();
        var temporal = Post.Temporal;
        _preparedForward = TemporalActive ? ActiveCamera.Forward : default;
        if (!TemporalActive && aa.Mode == AntiAliasingMode.None && temporal.Upscale == TemporalUpscale.Native &&
            temporal.HistoryDetail == TemporalHistoryDetail.Fine)
            return null;
        var caps = _gd.Capabilities;
        var fallback = TemporalDetailMath.Fallback(temporal.HistoryDetail, _frameResolves, _latchedDisplayWidth,
            _latchedDisplayHeight, caps.MaxRenderTexture2DDimension, temporal.HistoryDetailPixelLimit, caps.MaxColorAttachments);
        var detail = fallback == TemporalHistoryDetailFallback.None && temporal.HistoryDetail == TemporalHistoryDetail.Fine
            ? TemporalHistoryDetail.Fine : TemporalHistoryDetail.Display;
        var ao = Post.AmbientOcclusion;
        bool hasAo = ao.Enabled && ao.Strength != 0;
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

    void PublishNativeTemporalDiagnostics()
    {
        khaoz_render_temporal_diagnostics state = default;
        CopyNativeRecordedDiagnostics((uint)khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref state, 1)));
        _pendingNativeCut = false;
        _frameStats.AddInstanceUpload(state.motion_upload_bytes);
        if (_publishedTemporalFrame == state.frame_index) return;
        _publishedTemporalFrame = state.frame_index;
        _historyForward = _preparedForward;
        TemporalHistoryDetailInEffect = (TemporalHistoryDetail)state.history_detail;
        TemporalHistoryDetailFallback = (TemporalHistoryDetailFallback)state.detail_fallback;
        _lastTemporalDiagnostics = new(state.frame_index, (int)state.phase, new Vector2(state.jitter_x, state.jitter_y),
            (int)state.keyed_rigid, 0, (int)state.collisions, state.history_valid != 0, (TemporalResetReason)state.last_reset,
            state.internal_width, state.internal_height, state.display_width, state.display_height, (TemporalUpscale)state.preset);
    }
}
