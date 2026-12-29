using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed class TileChangeRecorder(TileWorldDocument world, TileWorldStart start)
{
    private readonly List<TileRegionChange> _regions = [];
    private readonly TileRecordedRows<TileObject, TileObjectValues, long, (int, int, int, long)> _objects =
        new(static row => row.Id, TileEditRows.ObjectKey, TileEditRows.Same, static item => item.MarkValues());
    private readonly TileRecordedRows<TileMarker, TileMarkerValues, string, (int, int, int, string)> _markers =
        new(static row => TileFileText.Spelling(row.Name), TileEditRows.MarkerKey, TileEditRows.Same, static item => item.MarkValues());
    private TileOrderedGroups<TileObject, TileObjectValues, (int, int, int, long)>? _objectGroups;
    private TileOrderedGroups<TileMarker, TileMarkerValues, (int, int, int, string)>? _markerGroups;
    private readonly List<TileChangedArea> _areas = [];

    internal static TileWorldChange Record(TileWorldDocument world, TileWorldStart start,
        Dictionary<TileRegion, TileRegionJoin>? joined) =>
        world.Now == start.At ? new() { Document = world, Regions = [], RecordedAreas = [] } : new TileChangeRecorder(world, start).Read(joined);

    private TileWorldChange Read(Dictionary<TileRegion, TileRegionJoin>? joined)
    {
        if (world.RegionMembershipVersion == start.RegionMembership)
        {
            foreach (var previous in start.Starts)
                if (previous.Region.NeedsRollback(previous)) ReadRegion(previous.Region, previous.Mark);
        }
        else ReadMembership(joined);

        var objects = _objects.Finish();
        var markers = _markers.Finish();
        var objectGroups = _objectGroups?.Finish() ?? [];
        var markerGroups = _markerGroups?.Finish() ?? [];
        var parts = TileChangeParts.Record(world, start);
        if (start.Header.PlaneCount != world.PlaneCount) TileChangeParts.ValidateRecordedPlanes(world);
        AddObjectAreas(objects);
        foreach (var group in objectGroups)
            _areas.Add(new(RegionArea(group.Region), group.Before[0].Plane, true));
        if (parts is not null) TileChangeParts.AddAreas(world, parts, _areas);
        return new()
        {
            Document = world, Regions = _regions.ToArray(), Objects = objects, Markers = markers,
            ObjectGroups = objectGroups, MarkerGroups = markerGroups, Parts = parts, RecordedAreas = _areas.ToArray(),
        };
    }

    private void ReadMembership(Dictionary<TileRegion, TileRegionJoin>? joined)
    {
        var before = new Dictionary<RegionCoord, TileRegionStart>(start.Starts.Length);
        foreach (var previous in start.Starts) before.Add(previous.Region.Coord, previous);
        if (joined is not null)
            foreach (var join in joined.Values)
                if (join.Arrival == TileArrival.Loaded && start.Known.Known.ContainsKey(join.Start.Region.Coord))
                    before.TryAdd(join.Start.Region.Coord, join.Start);

        foreach (var (key, _) in start.Known.Order)
            if (!before.ContainsKey(key) && (world.GetRegion(key) is not null || !world.UnloadedRegionHashes.ContainsKey(key)))
                throw TileEditConflicts.Unloaded(key);

        foreach (var (key, previous) in before)
        {
            var current = world.GetRegion(key);
            if (ReferenceEquals(previous.Region, current))
            {
                if (current!.NeedsRollback(previous)) ReadRegion(current, previous.Mark);
            }
            else if (current is null)
            {
                if (!world.UnloadedRegionHashes.ContainsKey(key))
                    AddWhole(key, (previous.Region, previous.Mark), null);
            }
            else if (joined is not null && joined.TryGetValue(current, out var arrival) && arrival.Arrival == TileArrival.Loaded)
                ReadRegion(current, previous.Mark);
            else AddWhole(key, (previous.Region, previous.Mark), current.Mark());
        }

        foreach (var region in world.LoadedRegions)
            if (!before.ContainsKey(region.Coord)) AddWhole(region.Coord, null, region.Mark());
    }

    private void ReadRegion(TileRegion region, TileRegionMark before)
    {
        TileLayerChange[] layers = TileLayerRecorder.Record(before, region, start.Header.PlaneHeight);
        if (!region.ObjectRows.KeptStepMark(before.Objects))
        {
            var (old, next) = before.Objects.Items.Length < 2 || region.Objects.Count < 2 ? default :
                (_objectGroups ??= new(TileEditRows.ObjectKey, static item => item.MarkValues(), TileEditRows.Same))
                .Find(region.Coord, before.Objects, region.Objects);
            _objects.Add(region.Coord, before.Objects, region.Objects, old, next);
        }
        if (!region.MarkerRows.KeptStepMark(before.Markers))
        {
            var (old, next) = before.Markers.Items.Length < 2 || region.Markers.Count < 2 ? default :
                (_markerGroups ??= new(TileEditRows.MarkerKey, static item => item.MarkValues(), TileEditRows.Same))
                .Find(region.Coord, before.Markers, region.Markers);
            _markers.Add(region.Coord, before.Markers, region.Markers, old, next);
        }
        if (layers.Length == 0) return;
        _regions.Add(new() { Coord = region.Coord, Layers = layers });
        foreach (var layer in layers)
        {
            var rect = TileLayerRecorder.Area(region.Coord, layer.Tiles);
            if (layer.Layer == 0) rect = HeightArea(rect);
            _areas.Add(new(rect, layer.Plane, false));
            if (layer.Plane != 0 || layer.Layer != 0) continue;
            for (int plane = 1; plane < region.Planes.Length; plane++)
                if (before.Planes[plane].Blocks[0] is null || region.Plane(plane).Heights is null)
                    _areas.Add(new(rect, plane, false));
        }
    }

    internal static TileRect HeightArea(TileRect rect)
    {
        int x = rect.X == int.MinValue ? 0 : 1;
        int z = rect.Z == int.MinValue ? 0 : 1;
        return new(rect.X - x, rect.Z - z, rect.Width + x, rect.Height + z);
    }

    private void AddWhole(RegionCoord coord, (TileRegion Region, TileRegionMark Content)? gone, TileRegionMark? made)
    {
        _regions.Add(new() { Coord = coord, Gone = gone, Made = made });
        var rect = RegionArea(coord);
        int planes = Math.Max(gone?.Content.Planes.Length ?? 0, made?.Planes.Length ?? 0);
        for (int plane = 0; plane < planes; plane++) _areas.Add(new(rect, plane, true));
    }

    private void AddObjectAreas(TileItemChange<TileObjectValues>[] objects)
    {
        if (objects.Length == 0) return;
        var found = new HashSet<(RegionCoord, int)>();
        foreach (var row in objects)
        {
            Add(row.RegionBefore, row.Before?.Plane);
            Add(row.RegionAfter, row.After?.Plane);
        }

        void Add(RegionCoord? region, int? plane)
        {
            if (region is RegionCoord coord && plane is int layer && found.Add((coord, layer)))
                _areas.Add(new(RegionArea(coord), layer, true));
        }
    }

    internal static TileRect RegionArea(RegionCoord coord) =>
        new(coord.OriginX, coord.OriginZ, TileRegion.Size, TileRegion.Size);
}
