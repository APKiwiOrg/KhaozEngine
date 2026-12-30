using System;
using System.Collections.Generic;
using KhaozEngine.Terrain;

namespace KhaozEngine.TileWorld;

// Cover of profile-managed regions, built on a worker from a lease, or from a capture where only the managed build
// serves the region. The legacy synchronous path stays in TileWorldView.Foliage.cs.
public sealed partial class TileWorldView
{
    // Solid, roof and door footprints by region, so a capture queries its neighbourhood without walking the world.
    // Null until the first cover request in a world with a foliage layer, so a legacy or cover-free view never
    // scans its objects.
    TileCoverObjectIndex? _coverObjects;
    // Anchor regions whose objects changed or streamed since the last capture. Refreshed at capture rather than
    // at the notification, because a region that streams out is unloaded from the source after it is announced.
    // Recorded only while the index exists, because creating it scans the current document.
    readonly HashSet<RegionCoord> _coverObjectsStale = new();

    internal bool HasCoverObjectIndex => _coverObjects is not null;

    internal int StaleCoverObjectRegions => _coverObjectsStale.Count;

    /// <summary>Queues one gameplay region's cover, or clears it without a foliage layer or a stored region.</summary>
    void RequestCover(RegionCoord region, RegionHandles handles, TileWorldDocument? ground,
                      TileWorldCatalogs materials)
    {
        // A host can delete a region that is still loaded, and the published world then has nothing to read.
        if (_doc.FoliageLayers.Count == 0 || _doc.GetRegion(region) is null)
        {
            CancelCover(region);
            ReplaceCover(handles, Array.Empty<GroundCoverInstance>());
            return;
        }
        GroundCoverFoliageCapture? foliage =
            _scene.CaptureGroundCover(_propMeshes, _options.GroundCover, FoliageModelIds());
        TileCoverJob job = TileCoverRowsInput.Take(_doc, _catalogs, region, _mesher.SmoothNormals) is { } rows
            ? rows
            : TileCoverBuildInput.Capture(_doc.FoliageLayers, ground ?? CaptureGround(region),
                materials, region, _mesher.SmoothNormals, CoverObjects());
        long generation = NextProfileGeneration();
        handles.CoverGeneration = generation;
        TileCoverJob input = job with
        {
            Foliage = foliage,
            Held = handles.Cover.Count > 0 ? handles.Cover : null,
        };
        if (input is TileCoverRowsInput taken) CoverTaken?.Invoke(taken);
        _profileBuilds.Request(new TileWorldBuildRequest<TileProfileBuildInput>(CoverKey(region), generation, input));
    }

    /// <summary>Drops any queued or running cover build of one region, so its result can never land.</summary>
    void CancelCover(RegionCoord region)
    {
        _profileBuilds.Cancel(CoverKey(region));
        if (_loaded.TryGetValue(region, out RegionHandles? handles)) handles.CoverGeneration = 0;
    }

    IEnumerable<string> FoliageModelIds()
    {
        foreach (TileFoliageLayer layer in _doc.FoliageLayers)
            foreach (TileFoliageArchetype archetype in layer.Archetypes)
                yield return archetype.Id;
    }

    // Cover lands only on the gameplay generation that asked for it. The batch it replaces is released here,
    // on the scene thread, exactly once.
    void ApplyCover(RegionCoord region, long generation, TileCoverBuildOutput built)
    {
        if (!_loaded.TryGetValue(region, out RegionHandles? handles) ||
            handles.Residency != TileRegionResidencyState.Gameplay || handles.CoverGeneration != generation)
            return;
        using var releases = _release.Enter();
        handles.CoverGeneration = 0;
        // Only the batch depends on models and policy. Without it the next draw expands the rows itself.
        if (built.Foliage is { } foliage) _scene.AdoptGroundCover(foliage, _propMeshes, _options.GroundCover);
        ReplaceCover(handles, built.Cover);
    }

    void ReplaceCover(RegionHandles handles, IReadOnlyList<GroundCoverInstance> cover)
    {
        IReadOnlyList<GroundCoverInstance> old = handles.Cover;
        if (ReferenceEquals(old, cover)) return;
        if (old.Count > 0) _release.Add(_scene.ReleaseGroundCover, old);
        GeneratedCoverCount += cover.Count - old.Count;
        handles.Cover = cover;
    }

    void MarkCoverObjectsStale(RegionCoord region)
    {
        if (_coverObjects is not null) _coverObjectsStale.Add(region);
    }

    void MarkCoverObjectsStale(TileRect worldRect)
    {
        if (_coverObjects is null) return;
        RegionCoord min = RegionCoord.Of(worldRect.X, worldRect.Z);
        RegionCoord max = RegionCoord.Of(worldRect.X1 - 1, worldRect.Z1 - 1);
        for (int rz = min.Rz; rz <= max.Rz; rz++)
            for (int rx = min.Rx; rx <= max.Rx; rx++)
                _coverObjectsStale.Add(new RegionCoord(rx, rz));
    }

    // Creation scans the current document, so nothing recorded before it can be stale.
    TileCoverObjectIndex CoverObjects()
    {
        if (_coverObjects is null)
        {
            _coverObjects = new TileCoverObjectIndex(_doc, _catalogs);
            _coverObjectsStale.Clear();
            return _coverObjects;
        }
        foreach (RegionCoord region in _coverObjectsStale) _coverObjects.Refresh(region);
        _coverObjectsStale.Clear();
        return _coverObjects;
    }

    static TileWorldBuildKey CoverKey(RegionCoord region) => new(region, -1, TileWorldBuildKind.Cover);
}
