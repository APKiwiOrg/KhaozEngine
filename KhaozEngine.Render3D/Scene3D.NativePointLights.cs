using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    khaoz_render_point_cluster_view CaptureNativePointClusterView()
    {
        if (_lights.Count == 0) return default;

        var raster = GpuClip.Correct(_currentFrameView.JitteredViewProjection, _gd.Capabilities);
        var cluster = new khaoz_render_point_cluster_view
        {
            fused_transforms = NativeFrameMath.FusedTransforms,
            shadows_enabled = Post.Quality.Shadows.PointShadows.Enabled ? 1u : 0u,
        };
        Put(cluster.camera_forward, ActiveCamera.Forward);
        if (ClusterFrameGrid.Finite(raster) && Matrix4x4.Invert(raster, out var inverse))
        {
            cluster.has_inverse = 1;
            Put(cluster.inverse_raster_view_projection, inverse);
        }
        return cluster;
    }

    void PublishNativePointLightDiagnostics()
    {
        khaoz_render_point_cluster_diagnostics native = default;
        var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref native, 1));
        CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_POINT_CLUSTERS, bytes);
        PointLightClusters = new((int)native.submitted_light_count, (int)native.cluster_count,
            (int)native.light_reference_count, (int)native.overflowed_cluster_count,
            (PointLightClusterProjection)native.projection, native.near_depth, native.far_depth);
    }
}
