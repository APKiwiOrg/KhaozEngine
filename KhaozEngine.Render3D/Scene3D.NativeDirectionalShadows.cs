using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_shadow_pass_flags;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    ShadowCascadeCounts _nativeCascadeSpanCounts;

    NativeFrameSettings CaptureNativeFrameSettings()
    {
        var shadows = Post.Quality.Shadows;
        if (shadows.Mode == ShadowMode.Off) return new(Post);

        var shadow = new khaoz_render_shadow_settings
        {
            requested_mode = (uint)shadows.Mode,
            effective_mode = (uint)shadows.ResolveFor(_gd.Capabilities).Effective,
            resolution = (uint)_model.ShadowMap.Resolution,
            cascade_count = (uint)_model.ShadowMap.CascadeCount,
            cascade_culling = ShadowCascadeCulling ? 1u : 0u,
            cull_merge_gap = ShadowCullMergeGap,
            terrain_casts_shadows = TerrainCastsShadows ? 1u : 0u,
            near_distance = shadows.ShadowNearDistance,
            max_distance = shadows.ShadowMaxDistance,
            strength = shadows.ShadowStrength,
            normal_offset = shadows.ShadowNormalOffset,
            constant_bias = shadows.ShadowConstantBias,
            slope_bias = shadows.ShadowSlopeBias,
            blend = shadows.ShadowCascadeBlend,
            hold_texels = _frameResolves ? Post.Temporal.ShadowLightHoldTexels : shadows.ShadowLightHoldTexels,
            hold_caster_height = shadows.ShadowLightHoldCasterHeight,
            blob_opacity = shadows.BlobOpacity,
            blob_edge_softness = shadows.BlobEdgeSoftness,
            blob_fade_height = shadows.BlobFadeHeight,
            blob_ground_y_tolerance = shadows.BlobGroundYTolerance,
            blob_ground_max_step = shadows.BlobGroundMaxStep,
        };
        Put(shadow.camera_forward, ActiveCamera.Forward);
        Put(shadow.blob_color, shadows.BlobColor.ToVector4());
        if (_captureShadowDomain is { } capture)
            WriteCaptureDomain(ref shadow, capture);
        return new(Post, in shadow);
    }

    static void WriteCaptureDomain(ref khaoz_render_shadow_settings shadow, ShadowCaptureDomain capture)
    {
        int count = capture.Centres.Count;
        shadow.capture_count = (uint)count;
        Put(shadow.capture_direction_to_light, capture.DirectionToLight);
        Span<float> centers = shadow.capture_centers_and_radii;
        Span<float> mins = shadow.capture_caster_mins;
        Span<float> maxes = shadow.capture_caster_maxes;
        for (int i = 0; i < count; i++)
        {
            Put(centers[(i * 4)..], new Vector4(capture.Centres[i], capture.Radii[i]));
            Put(mins[(i * 3)..], capture.CasterVolumes[i].Min);
            Put(maxes[(i * 3)..], capture.CasterVolumes[i].Max);
        }
    }

    static void Put<T>(Span<float> target, in T value) where T : unmanaged =>
        MemoryMarshal.Write(MemoryMarshal.AsBytes(target), in value);

    void PublishNativeShadowDiagnostics()
    {
        _shadowPassSkippedLastFrame = false;
        _lastShadowPassDiagnostics = default;
        khaoz_render_shadow_diagnostics native = default;
        var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref native, 1));
        if (CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_DIRECTIONAL_SHADOW, bytes) == 0) return;

        var flags = (khaoz_render_shadow_pass_flags)native.flags;
        bool rendered = (flags & KHAOZ_RENDER_SHADOW_RENDERED) != 0;
        _shadowPassSkippedLastFrame = !rendered;
        _shadowCasterCandidateCount = (int)native.caster_candidates;
        _lastShadowPassDiagnostics = new ShadowPassDiagnostics(
            active: true, rendered, skipped: !rendered,
            hadPrevious: (flags & KHAOZ_RENDER_SHADOW_HAD_PREVIOUS) != 0,
            anySkinnedCaster: false, skinnedCastersCleared: false,
            resolutionChanged: (flags & KHAOZ_RENDER_SHADOW_RESOLUTION_CHANGED) != 0,
            lightMatrixChanged: (flags & KHAOZ_RENDER_SHADOW_LIGHT_MATRIX_CHANGED) != 0,
            casterDataChanged: (flags & KHAOZ_RENDER_SHADOW_CASTER_DATA_CHANGED) != 0,
            skinnedCasterCount: 0, cascadeCount: (int)native.cascade_count,
            rigidSpanCounts: native.rigid_span_counts, rigidDrawCalls: (int)native.rigid_draw_calls, skinnedDrawCalls: 0);

        if (!rendered) return;
        for (int cascade = 0; cascade < ShadowSettings.MaxCascades; cascade++)
        {
            _nativeCascadeSpanCounts[cascade] = native.rigid_span_counts[cascade];
            _cascadeCasterCounts[cascade] = native.cascade_caster_counts[cascade];
        }
    }
}
