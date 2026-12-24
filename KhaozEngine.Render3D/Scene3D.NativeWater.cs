using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Native.Interop.khaoz_render_water_column_path;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    readonly NativeWaterCapture _nativeWater = new();
    WaterFrameStats _nativeWaterStats;

    NativeWater CaptureNativeWater(in NativeFrameSettings settings) =>
        _nativeWater.Capture(CollectionsMarshal.AsSpan(_waterPlanes), ResolveBoundedWater(), in _currentFrameView,
            ToRender(ActiveCamera.Eye), Post, in settings.Environment);

    // A view without water records no count, so the last one with water stands, as on the managed renderer.
    void PublishNativeWaterStats(NativeSceneRenderer native)
    {
        if (native.TryReadClipmapRebuilds(out uint rebuilds)) _nativeWaterStats = new(0, 0d, (int)rebuilds);
        PublishNativeWaterColumn(native);
    }

    // A view that copied nothing records nothing, and managed then reports a frame without column light.
    void PublishNativeWaterColumn(NativeSceneRenderer native)
    {
        bool copied = native.TryReadWaterColumn(out khaoz_render_water_column column);
        WaterColumnLightDiagnostics = new((int)column.planes, copied, (khaoz_render_water_column_path)column.path switch
        {
            KHAOZ_RENDER_WATER_COLUMN_MSAA_RESOLVE => WaterColumnCopyPath.MsaaResolve,
            KHAOZ_RENDER_WATER_COLUMN_SINGLE_SAMPLE_COPY => WaterColumnCopyPath.SingleSampleCopy,
            _ => WaterColumnCopyPath.None,
        });
    }

    void PublishNativeWaterVolumes(NativeSceneRenderer native)
    {
        native.TryReadWaterVolumes(out khaoz_render_water_volumes volumes);
        WaterVolumeClusters = new((int)volumes.record_count, (int)volumes.dropped_record_count,
            (int)volumes.reference_count, (int)volumes.overflowed_cluster_count);
    }

    // Like the plan of the managed renderer, a view without an opt-in counts nothing.
    void PublishNativeWaterCaustics(NativeSceneRenderer native)
    {
        native.TryReadWaterCaustics(out khaoz_render_water_caustics caustics);
        WaterCausticDiagnostics = new((int)caustics.opted_in_planes, (int)caustics.drawn_planes,
            (int)caustics.ocean_planes, (int)caustics.overflow_planes, (int)caustics.layers);
    }

    // The managed ocean advances once per Begin, so a second view with water has no state to draw from.
    void RefuseLaterWater(NativeSceneRenderer native)
    {
        if (_waterPlanes.Count > 0 || _boundedWater.Count > 0) throw native.CreateLaterWaterRefusal();
    }
}
