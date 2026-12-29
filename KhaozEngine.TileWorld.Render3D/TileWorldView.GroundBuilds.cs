using System;
using System.Collections.Generic;
using KhaozEngine.Render3D;
using KhaozEngine.Terrain;

namespace KhaozEngine.TileWorld;

// Synchronous ground preparation and the accepted CPU source table share mesh admission with worker builds.
public sealed partial class TileWorldView
{
    // WaterDepthMode is init-only and captured at construction. Changing policy requires a new view.
    bool GroundSurfaceRequested => _waterDepthMode == TileWaterDepthMode.AuthoredBed;

    // Null is unavailable, including an unloaded or pending source. A retained empty snapshot is known empty.
    internal TileGroundSurfaceSnapshot? AcceptedGroundSurface(RegionCoord region, int plane) =>
        _loaded.TryGetValue(region, out RegionHandles? handles) && (uint)plane < (uint)handles.Surfaces.Length
            ? handles.Surfaces[plane] : null;

    // Every plane becomes a change of its own and all of them publish as one, so nothing that follows can leave the
    // region half loaded. A throw before the swap leaves nothing loaded, and nothing is unwound after it.
    void LoadGameplayRegion(RegionCoord region)
    {
        WaterAvailabilityChanged(region);
        var props = new TileRegionProps[_planes];
        var changes = new TileWaterChange[_planes];
        var handles = new RegionHandles(new MeshHandle?[_planes], props, Array.Empty<GroundCoverInstance>(),
            TileRegionResidencyState.Gameplay, profileManaged: false);
        try
        {
            for (int plane = 0; plane < _planes; plane++)
            {
                TileWaterPreparation water = CaptureWater(region, plane);
                changes[plane] = NewChange((region, plane), BuildGroundCpu(region, plane), water);
                props[plane] = _propClusters.Build(_doc, region, plane, OverrideLookup());
            }
            handles.Cover = BuildCover(region);
            // The sources that arrived for these captures are part of them already.
            for (int plane = 0; plane < _planes; plane++)
                if (_dirty.Remove((region, plane))) _dirtyOrder.Remove((region, plane));
            _loaded[region] = handles;
            GeneratedCoverCount += handles.Cover.Count;
            if (_planes > 0) Finish(changes);
        }
        catch when (!_published.Exists(change => Array.IndexOf(changes, change) >= 0))
        {
            if (_loaded.Remove(region)) GeneratedCoverCount -= handles.Cover.Count;
            for (int plane = 0; plane < _planes; plane++) ReleaseWater(region, plane);
            throw;
        }
        finally
        {
            // A scene callback can have unloaded it during the upload.
            if (_loaded.ContainsKey(region)) RequestPropClusters(props);
        }
    }

    // Publishes ground that was built on this thread. In a frame only ground that needs no proof comes here.
    internal void PublishGround(RegionCoord region, int plane, TileGroundCpuBuild ground, TileWaterPreparation water)
    {
        if (GroundAdmitted(ground, water)) Finish([NewChange((region, plane), ground, water)]);
        else Queue(region, plane);
    }

    internal bool GroundAdmitted(TileGroundCpuBuild ground, TileWaterPreparation water) =>
        (ground.Surface is not null) == GroundSurfaceRequested && water.Stamp.ScaleIsCurrent(_doc);

    // The synchronous factory used by both initial load and flush. Legacy views skip optical work entirely.
    internal TileGroundCpuBuild BuildGroundCpu(RegionCoord region, int plane)
    {
        _onCpuBuild?.Invoke(new TileWorldBuildKey(region, plane, TileWorldBuildKind.FullGround));
        return TileGroundCpuBuild.Build(_doc, _catalogs, region, plane, TileGroundLod.Full, _mesher, GroundSurfaceRequested);
    }
}
