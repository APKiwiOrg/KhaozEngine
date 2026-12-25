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
    ShadowLayoutRequest? _nativeShadowLayout;

    ShadowLayoutRequest NativeShadowLayout => _nativeShadowLayout ??
        new(_model.ShadowMap.Resolution, _model.ShadowMap.CascadeCount);

    ShadowLayoutReplacementResult ReplaceNativeShadowLayout(NativeSceneRenderer renderer, int resolution, int cascadeCount)
    {
        var active = NativeShadowLayout;
        if (active.Resolution == resolution && active.CascadeCount == cascadeCount)
            return ShadowLayoutReplacementResult.Unchanged;
        bool replaced = renderer.ConfigureShadowLayout(resolution, cascadeCount);
        if (replaced) _nativeShadowLayout = new(resolution, cascadeCount);
        active = NativeShadowLayout;
        Post.Quality.Shadows.CommitAtlas();
        Post.Quality.Shadows.CommitAtlasReplacement(active.Resolution, active.CascadeCount);
        return replaced ? ShadowLayoutReplacementResult.Replaced : ShadowLayoutReplacementResult.Failed;
    }

    NativeFrameSettings CaptureNativeFrameSettings(AntiAliasing aa, bool mipDownsample, ulong lookKey,
        in khaoz_render_environment_settings environment)
    {
        var shadows = Post.Quality.Shadows;
        var pointShadow = CaptureNativePointShadows(shadows.PointShadows);
        var occlusion = CaptureAmbientOcclusionPacket();
        var interiorCut = CaptureInteriorCutPacket();
        khaoz_render_shadow_capture domain = default;
        if (_captureShadowDomain is { } capture)
            WriteCaptureDomain(ref domain, capture);

        uint terrainCasts = TerrainCastsShadows ? 1u : 0u;
        if (shadows.Mode == ShadowMode.Off)
        {
            // Lamps draw their shadows without a key shadow and ask the same rule.
            var lampsAlone = new khaoz_render_shadow_settings { terrain_casts_shadows = terrainCasts };
            return new(Post, aa, mipDownsample, in lampsAlone, in domain, lookKey, in pointShadow, in environment,
                TemporalQualityFlags(), in occlusion, in interiorCut);
        }
        var layout = _nativeRenderer is null
            ? new ShadowLayoutRequest(_model.ShadowMap.Resolution, _model.ShadowMap.CascadeCount)
            : NativeShadowLayout;
        var shadow = new khaoz_render_shadow_settings
        {
            requested_mode = (uint)shadows.Mode,
            effective_mode = (uint)shadows.ResolveFor(_gd.Capabilities).Effective,
            resolution = (uint)layout.Resolution,
            cascade_count = (uint)layout.CascadeCount,
            cascade_culling = ShadowCascadeCulling ? 1u : 0u,
            cull_merge_gap = ShadowCullMergeGap,
            terrain_casts_shadows = terrainCasts,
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
        var live = Vector3.Normalize(Post.LightDirection);
        var direction = _captureShadowDomain is { } fixedDomain ? -fixedDomain.DirectionToLight : live;
        float holdAngle = _hasHeldLightDir && shadow.hold_texels > 0f && _captureShadowDomain is null
            ? ShadowLightHold.AngleBetween(_heldLightDir, live)
            : float.PositiveInfinity;
        NativeShadowMath.Write(ref shadow, _currentFrameView.ViewProjection, direction, holdAngle);
        return new(Post, aa, mipDownsample, in shadow, in domain, lookKey, in pointShadow, in environment, TemporalQualityFlags(),
            in occlusion, in interiorCut);
    }

    static void WriteCaptureDomain(ref khaoz_render_shadow_capture domain, ShadowCaptureDomain capture)
    {
        int count = capture.Centres.Count;
        domain.count = (uint)count;
        Span<float> centers = domain.centers_and_radii;
        Span<float> mins = domain.caster_mins;
        Span<float> maxes = domain.caster_maxes;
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

        _hasHeldLightDir = native.has_held_light != 0;
        if (_hasHeldLightDir)
            _heldLightDir = MemoryMarshal.Read<Vector3>(MemoryMarshal.AsBytes<float>(native.held_light_direction));

        var flags = (khaoz_render_shadow_pass_flags)native.flags;
        bool rendered = (flags & KHAOZ_RENDER_SHADOW_RENDERED) != 0;
        _shadowPassSkippedLastFrame = !rendered;
        _shadowCasterCandidateCount = (int)native.caster_candidates;
        _lastShadowPassDiagnostics = new ShadowPassDiagnostics(
            active: true, rendered, skipped: !rendered,
            hadPrevious: (flags & KHAOZ_RENDER_SHADOW_HAD_PREVIOUS) != 0,
            anySkinnedCaster: (flags & KHAOZ_RENDER_SHADOW_ANY_SKINNED_CASTER) != 0,
            skinnedCastersCleared: (flags & KHAOZ_RENDER_SHADOW_SKINNED_CASTERS_CLEARED) != 0,
            resolutionChanged: (flags & KHAOZ_RENDER_SHADOW_RESOLUTION_CHANGED) != 0,
            lightMatrixChanged: (flags & KHAOZ_RENDER_SHADOW_LIGHT_MATRIX_CHANGED) != 0,
            casterDataChanged: (flags & KHAOZ_RENDER_SHADOW_CASTER_DATA_CHANGED) != 0,
            skinnedCasterCount: (int)native.skinned_caster_count, cascadeCount: (int)native.cascade_count,
            rigidSpanCounts: native.rigid_span_counts, rigidDrawCalls: (int)native.rigid_draw_calls,
            skinnedDrawCalls: (int)native.skinned_draw_calls);

        if (!rendered) return;
        for (int cascade = 0; cascade < ShadowSettings.MaxCascades; cascade++)
        {
            _nativeCascadeSpanCounts[cascade] = native.rigid_span_counts[cascade];
            _cascadeCasterCounts[cascade] = native.cascade_caster_counts[cascade];
        }
    }

    internal float[] ReadNativeShadowMap()
    {
        int bytes = CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_CASCADE_ATLAS, []);
        if (bytes == 0) return [];
        float[] image = new float[bytes / sizeof(float)];
        CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_CASCADE_ATLAS, MemoryMarshal.AsBytes(image.AsSpan()));
        return image;
    }
}
