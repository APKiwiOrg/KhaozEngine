using System;
using KhaozEngine.Render3D;
using KhaozEngine.Terrain;

namespace KhaozEngine.TileWorld;

// Background ground ownership of the regions a residency ring keeps. The public LoadRegion stays synchronous.
public sealed partial class TileWorldView
{
    void LoadProfileRegion(RegionCoord region, TileRegionResidencyState residency)
    {
        WaterAvailabilityChanged(region);
        var props = new TileRegionProps[_planes];
        for (int plane = 0; plane < _planes; plane++)
            props[plane] = _propClusters.Build(_doc, region, plane, OverrideLookup());

        var handles = new RegionHandles(new MeshHandle?[_planes], props, Array.Empty<GroundCoverInstance>(),
            residency, profileManaged: true);
        _loaded[region] = handles;
        _pickInputs.MarkRegionsStale();
        MarkCoverObjectsStale(region);
        RequestPropClusters(props);
        if (residency == TileRegionResidencyState.Gameplay) RequestGameplay(region, handles);
        else RequestGround(region, handles, TileGroundLod.Coarse4);
    }

    // Retains the accepted meshes, props and clusters, and any coarse build still pending, until full ground
    // and cover replace them. Nothing here builds, and the region's objects are not scanned again.
    void PromoteToGameplay(RegionCoord region, RegionHandles handles)
    {
        handles.ProfileManaged = true;
        handles.Residency = TileRegionResidencyState.Gameplay;
        _pickInputs.MarkRegionsStale();
        RequestGameplay(region, handles);
    }

    // Full ground and cover, which share the region's captured materials.
    void RequestGameplay(RegionCoord region, RegionHandles handles)
    {
        TileWorldDocument? snapshot = GroundSurfaceRequested ? CaptureGround(region) : null;
        TileWorldCatalogs materials = CaptureMaterials();
        RequestGround(region, handles, TileGroundLod.Full, snapshot, materials);
        RequestCover(region, handles, snapshot, materials);
    }

    // The full ground keeps its water until the coarse ground replaces both.
    void DemoteToDecor(RegionCoord region, RegionHandles handles)
    {
        handles.ProfileManaged = true;
        CancelCover(region);
        ReplaceCover(handles, Array.Empty<GroundCoverInstance>());
        ReleaseAnimatedFoliage(handles);
        handles.Residency = TileRegionResidencyState.Decor;
        _pickInputs.MarkRegionsStale();
        RequestGround(region, handles, TileGroundLod.Coarse4);
    }

    // The mesher reads the published world, so only an optical surface needs a copy of the ground.
    void RequestGround(RegionCoord region, RegionHandles handles, TileGroundLod lod) =>
        RequestGround(region, handles, lod, GroundSurfaceRequested ? CaptureGround(region) : null, CaptureMaterials());

    void RequestGround(RegionCoord region, RegionHandles handles, TileGroundLod lod, TileWorldDocument? snapshot,
                       TileWorldCatalogs materials)
    {
        for (int plane = 0; plane < _planes; plane++)
            RequestGroundPlane(region, handles, plane, lod, snapshot, materials);
    }

    // A full request leaves a pending coarse build alone, so a promoted region keeps a fallback until full
    // ground lands. A coarse request replaces the full representation outright.
    void RequestGroundPlane(RegionCoord region, RegionHandles handles, int plane, TileGroundLod lod,
                            TileWorldDocument? snapshot, TileWorldCatalogs materials, bool marked = false)
    {
        TileWorldBuildKey key = GroundKey(region, plane, KindOf(lod));
        if (!IsCoarseFallback(region, plane, lod)) CancelChange(region, plane);
        TileWaterPreparation water = CaptureWater(region, plane);
        long generation = NextProfileGeneration();
        if (lod == TileGroundLod.Full)
        {
            handles.FullGroundGenerations[plane] = generation;
        }
        else
        {
            TileWorldBuildKey fullKey = GroundKey(region, plane, TileWorldBuildKind.FullGround);
            _profileBuilds.Cancel(fullKey);
            handles.FullGroundGenerations[plane] = 0;
            handles.CoarseGroundGenerations[plane] = generation;
        }
        TileGroundCapture capture = TileGroundCapture.Take(_doc, _catalogs, region, plane);
        GroundCaptured?.Invoke(capture);
        _profileBuilds.Request(new TileWorldBuildRequest<TileProfileBuildInput>(key, generation,
            new TileGroundBuildInput(capture, GroundSurfaceRequested ? snapshot : null, materials, region, plane, lod,
                _mesher, water)));
        TrackPendingWater(key, generation, water, marked);
    }

    // Coarse ground that waits for its proof stays while the full ground that replaces it is being built.
    bool IsCoarseFallback(RegionCoord region, int plane, TileGroundLod requested) => requested == TileGroundLod.Full &&
        _changes.TryGetValue((region, plane), out TileWaterChange? change) && change.Ground?.Surface?.Lod == TileGroundLod.Coarse4;

    static TileWorldBuildKey GroundKey(RegionCoord region, int plane, TileWorldBuildKind kind) =>
        new(region, plane, kind);

    static TileWorldBuildKind KindOf(TileGroundLod lod) => lod == TileGroundLod.Full
        ? TileWorldBuildKind.FullGround
        : TileWorldBuildKind.CoarseGround;

    // Full ground lands only on the gameplay generation that asked for it, and retires the coarse fallback.
    // Coarse ground lands only while no full replacement has been accepted since it was requested.
    void ApplyGround(TileWorldBuildKey key, long generation, TileGroundCpuBuild ground, TileWaterPreparation water)
    {
        if (!_loaded.TryGetValue(key.Region, out RegionHandles? handles)) return;
        int plane = key.Plane;
        if ((uint)plane >= (uint)_planes) return;
        if (key.Kind == TileWorldBuildKind.FullGround)
        {
            if (handles.Residency != TileRegionResidencyState.Gameplay ||
                handles.FullGroundGenerations[plane] != generation)
                return;
            TileWorldBuildKey coarseKey = GroundKey(key.Region, plane, TileWorldBuildKind.CoarseGround);
            _profileBuilds.Cancel(coarseKey);
            handles.CoarseGroundGenerations[plane] = 0;
        }
        else if (handles.CoarseGroundGenerations[plane] != generation)
        {
            return;
        }

        if (!GroundSurfaceRequested)
        {
            PublishGround(key.Region, plane, ground, water);
            return;
        }
        CancelChange(key.Region, plane);
        if (!GroundAdmitted(ground, water))
        {
            Queue(key.Region, plane);
            return;
        }
        TileWaterChange change = new(key.Region, plane, NextProfileGeneration(), ground, water)
        {
            Marked = _pendingWater.TryGetValue(key, out var pending) && pending.Generation == generation && pending.Marked,
        };
        _changes[change.Key] = change;
        _publication.SweepDue = true;
        if (_proof is not null) Finish([change]);
    }

    void CancelGround(RegionCoord region, int plane)
    {
        CancelChange(region, plane);
        _profileBuilds.Cancel(GroundKey(region, plane, TileWorldBuildKind.FullGround));
        _profileBuilds.Cancel(GroundKey(region, plane, TileWorldBuildKind.CoarseGround));
    }

    void InvalidateGround(RegionCoord region, RegionHandles handles, int plane)
    {
        CancelGround(region, plane);
        handles.FullGroundGenerations[plane] = 0;
        handles.CoarseGroundGenerations[plane] = 0;
    }
}
