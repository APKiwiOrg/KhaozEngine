using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    static readonly float PointShadowProjectionScale = PointShadowMath.FaceProjection(1f).M11;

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
        long bytesPerRow = 6L * layout.face_resolution * layout.face_resolution * 9L;
        _resolvedPointShadows = new(settings.Enabled && layout.base_rows != 0, (int)layout.face_resolution,
            (int)layout.base_rows, layout.flags != 0,
            layout.flags != 0 ? "The device refused the requested point-shadow atlas layout." : null,
            bytesPerRow * layout.base_rows, (int)layout.transient_rows, bytesPerRow * layout.transient_rows);
    }

    void PublishNativePointShadowDiagnostics()
    {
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
