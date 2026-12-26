using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_point_shadow_failure;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    static readonly float PointShadowProjectionScale = PointShadowMath.FaceProjection(1f).M11;
    khaoz_render_point_shadow_layout _lastNativePointShadowLayout;
    bool _nativePointShadowsEnabled;

    static khaoz_render_point_shadow_settings PackPointShadowSettings(PointShadowSettings settings) => new()
    {
        enabled = settings.Enabled ? 1u : 0u,
        face_resolution = (uint)settings.ResolvedFaceResolution,
        row_floor = (uint)settings.ResolvedMaxLights,
        static_budget = (uint)Math.Max(0, settings.MaxStaticRebuildsPerFrame),
        dynamic_budget = (uint)Math.Max(0, settings.MaxDynamicLightsPerFrame),
        filter = (uint)settings.Filter,
        bias = settings.ResolvedBias,
        slope_bias = settings.ResolvedSlopeBias,
        light_size = settings.ResolvedLightSizeMetres,
        max_penumbra = settings.ResolvedMaxPenumbraTexels,
        projection_scale = PointShadowProjectionScale,
    };

    khaoz_render_point_shadow_settings CaptureNativePointShadows(PointShadowSettings settings)
    {
        if (settings.Enabled)
            foreach (var light in _lights)
                if (light.Shadow.Requested)
                    return PackPointShadowSettings(settings);
        return default;
    }

    void ApplyNativePointShadowLayout(NativeSceneRenderer native, PointShadowSettings settings)
    {
        var layout = native.BeginPointShadows(PackPointShadowSettings(settings));
        _nativePointShadowsEnabled = settings.Enabled;
        PublishNativePointShadowLayout(in layout);
    }

    void PublishNativePointShadowLayout(in khaoz_render_point_shadow_layout layout)
    {
        long bytesPerRow = 6L * layout.face_resolution * layout.face_resolution * 9L;
        string? reason = null;
        if (layout.failure != 0)
        {
            reason = NativePointShadowRefusalKey(in layout) == NativePointShadowRefusalKey(in _lastNativePointShadowLayout)
                ? _resolvedPointShadows.Reason
                : DescribeNativePointShadowRefusal(in layout);
        }
        _lastNativePointShadowLayout = layout;
        _resolvedPointShadows = new(_nativePointShadowsEnabled && layout.base_rows != 0, (int)layout.face_resolution,
            (int)layout.base_rows, layout.failure != 0, reason,
            bytesPerRow * layout.base_rows, (int)layout.transient_rows, bytesPerRow * layout.transient_rows);
        if (layout.log_refusal != 0 && reason is not null) ReportNativePointShadowRefusal(reason);
    }

    void ReportNativePointShadowRefusal(string reason)
    {
        try
        {
            _shadowReconfigureLogger.Error(reason);
        }
        catch
        {
            // A caller-supplied clock can throw while reporting.
        }
    }

    static (uint Failure, uint Face, uint Rows, uint LiveFace, uint LiveRows, uint Statics)
        NativePointShadowRefusalKey(in khaoz_render_point_shadow_layout layout) =>
        (layout.failure, layout.requested_face_resolution, layout.requested_rows,
            layout.face_resolution, layout.base_rows, layout.static_requests);

    static string DescribeNativePointShadowRefusal(in khaoz_render_point_shadow_layout layout)
    {
        var failure = (khaoz_render_point_shadow_failure)layout.failure;
        var requested = new PointShadowLayout((int)layout.requested_face_resolution, (int)layout.requested_rows);
        if (failure is KHAOZ_RENDER_POINT_SHADOW_DEFAULT_BINDING)
            return PointShadowDefaultBindRefusal;
        if (failure is KHAOZ_RENDER_POINT_SHADOW_FRAME_FACES)
            return PointShadowFaceGrowthRefusalReason(requested);
        if (failure is KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_ATLAS or KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_BINDING
            or KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_FACES)
            return TransientRefusalReason(requested, failure switch
            {
                KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_FACES => "the device refused face storage",
                KHAOZ_RENDER_POINT_SHADOW_TRANSIENT_BINDING => "the receiver sets could not be rebuilt against the atlas",
                _ => "the device refused the atlas",
            });

        string cause = failure switch
        {
            KHAOZ_RENDER_POINT_SHADOW_STATIC_CAPACITY =>
                $"{layout.static_requests} static requests exceed the supported {PointShadowSettings.MaxLights} rows",
            KHAOZ_RENDER_POINT_SHADOW_BASE_BINDING => "the receiver sets could not be rebuilt against the atlas",
            _ => "the device refused the atlas or its pass",
        };
        return BasePointShadowRefusalReason(requested, cause, new((int)layout.face_resolution, (int)layout.base_rows));
    }

    void PublishNativePointShadowDiagnostics()
    {
        khaoz_render_point_shadow_layout layout = default;
        if (CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_LAYOUT,
                MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref layout, 1))) != 0)
            PublishNativePointShadowLayout(in layout);
        khaoz_render_point_shadow_diagnostics result = default;
        CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref result, 1)));
        PointShadowedLights = (int)result.shadowed_lights;
        _lastShadowPassDiagnostics = _lastShadowPassDiagnostics with
        {
            PointShadowedLights = PointShadowedLights,
            PointStaticRebuilds = (int)result.static_rebuilds,
            PointDynamicRenders = (int)result.dynamic_renders,
            PointTransientDemand = (int)result.transient_demand,
            PointTransientRowsRendered = (int)result.transient_rows_rendered,
            PointDynamicSkinnedDrawCalls = (int)result.dynamic_skinned_draws,
            PointStaticTransientSkinnedDrawCalls = (int)result.transient_skinned_draws,
            PointStaticFallbackSkinnedDrawCalls = (int)result.fallback_skinned_draws,
            PointStaticTransientRigidDrawCalls = (int)result.transient_rigid_draws,
            PointRigidFallbackRowsRendered = (int)result.rigid_fallback_rows,
            PointRigidTransitionRowsRendered = (int)result.rigid_transition_rows,
            PointFaceDrawCalls = (int)result.face_draws,
            PointSlotsInUse = (int)result.slots_in_use,
        };
    }

    internal float[] ReadNativePointShadowAtlas(bool transient)
    {
        var renderer = _nativeRenderer ?? throw new InvalidOperationException("Select the native renderer first.");
        int bytes = renderer.CopyPointShadowAtlas(transient, []);
        if (bytes == 0) return [];
        float[] image = new float[bytes / sizeof(float)];
        renderer.CopyPointShadowAtlas(transient, MemoryMarshal.AsBytes(image.AsSpan()));
        return image;
    }
}
