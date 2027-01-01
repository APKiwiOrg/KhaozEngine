using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Scene;

/// <summary>A footprint of a building that ends at ground of the map, with the place of its lattice.</summary>
internal sealed record MapSceneBuiltFootprint(MapSpaceFootprint Value, MapLatticeFrame Frame, MapResourceTransform? Pose);

/// <summary>The footprints of the chosen buildings that end at ground of the map, kept for one acquisition and charged to its preparation.</summary>
internal sealed class MapSceneBuiltFootprints(MapSceneData data, MapPreparationScope preparation)
{
    readonly List<MapSceneBuiltFootprint> _placed = [];
    readonly List<MapSpaceFootprint> _elsewhere = [];
    long _bytes;

    /// <summary>Takes the footprints of a building with their places out of its listing, so that no building is listed again for each of them.</summary>
    internal void Add(MapEffectiveEnumeration building)
    {
        MapSpaceFootprint[] ending = [.. building.Children.OfType<MapPrefabRecordChild>().Select(r => r.Value).OfType<MapSpaceFootprint>()
            .Where(f => OfTheMap(f.Lower.SurfaceId) || OfTheMap(f.Upper.SurfaceId))];
        if (ending.Length == 0) return;
        long bytes = ending.Sum(f => 256L + 4L * f.SlotCells.Count);
        preparation.Reserve(bytes);
        _bytes += bytes;
        var frames = Frames(building);
        foreach (MapSpaceFootprint footprint in ending)
            if (!OfTheMap(footprint.Lattice.SurfaceId) && frames.ContainsKey(footprint.Lattice.SurfaceId)) Place(footprint, building, frames);
            else _elsewhere.Add(footprint);
    }

    /// <summary>All of them, once every building is known. A lattice can belong to the map or to another building, which is listed once for all that stand on it.</summary>
    internal IReadOnlyCollection<MapSceneBuiltFootprint> Placed()
    {
        foreach (var on in _elsewhere.GroupBy(f => OfTheMap(f.Lattice.SurfaceId) ? null : data.Producing[new("Surface", f.Lattice.SurfaceId)]))
            if (on.Key is null)
                foreach (MapSpaceFootprint footprint in on)
                    _placed.Add(new(footprint, data.NativeRefs[footprint.Lattice.SurfaceId].Frame,
                        data.NativePoseByKey.GetValueOrDefault((MapPrefabChildKind.Surface, footprint.Lattice.SurfaceId)) is { } moved ? new(moved.Transform) : null));
            else
            {
                MapEffectiveEnumeration building = MapEffectiveResolutionKernel.Enumerate(data.Owners[on.Key].Input, data.Assets, metadataOnly: true);
                var frames = Frames(building);
                foreach (MapSpaceFootprint footprint in on) Place(footprint, building, frames);
            }
        _elsewhere.Clear();
        return _placed;
    }

    /// <summary>Gives the charge back when the ground is read.</summary>
    internal void Release()
    {
        _placed.Clear();
        preparation.Release(_bytes);
        _bytes = 0;
    }

    void Place(MapSpaceFootprint footprint, MapEffectiveEnumeration building, Dictionary<string, MapLatticeFrame> frames) =>
        _placed.Add(new(footprint, frames[footprint.Lattice.SurfaceId], new(building.Transforms[MapEffectiveContext.Key(MapPrefabChildKind.Surface, footprint.Lattice.SurfaceId)])));

    static Dictionary<string, MapLatticeFrame> Frames(MapEffectiveEnumeration building) =>
        building.Children.OfType<MapPrefabSurfaceChild>().ToDictionary(s => s.Surface.Id, s => s.Surface.Frame, StringComparer.Ordinal);

    bool OfTheMap(string? surface) => surface is not null && data.NativeRefs.ContainsKey(surface);
}
