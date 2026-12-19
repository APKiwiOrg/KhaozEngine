using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    ClusterFrameGrid? _nativePointClusterGrid;

    khaoz_render_point_cluster_view CaptureNativePointClusterView()
    {
        if (_lights.Count == 0) return default;

        var camera = ActiveCamera;
        var forward = camera.Forward;
        var raster = GpuClip.Correct(_currentFrameView.JitteredViewProjection, _gd.Capabilities);
        var cluster = new khaoz_render_point_cluster_view
        {
            fused_transforms = NativeFrameMath.FusedTransforms,
            shadows_enabled = Post.Quality.Shadows.PointShadows.Enabled ? 1u : 0u,
        };
        Put(cluster.camera_forward, forward);
        var grid = _nativePointClusterGrid ??= new ClusterFrameGrid();
        if (!grid.TryPrepare(raster, ToRender(camera.Eye), forward,
                _currentFrameView.Projection, _frameOrigin, out var inverse))
            return cluster;

        cluster.has_inverse = 1;
        Put(cluster.inverse_raster_view_projection, inverse);
        if (grid.Depth.W == 1f)
        {
            cluster.perspective_log_range = grid.Depth.Z;
            grid.SliceDepth[1..^1].CopyTo(cluster.perspective_split_depths);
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
