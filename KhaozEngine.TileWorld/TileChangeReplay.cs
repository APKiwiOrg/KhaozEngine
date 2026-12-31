using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed class TileChangeReplay
{
    private readonly TileWorldDocument _world;
    private readonly bool _forward;
    private readonly TileWorldChange _change;
    private readonly HashSet<RegionCoord> _remove = [];
    private readonly List<(RegionCoord Key, TileRegion? Instance, TileRegionMark Content)> _add = [];
    private readonly TileReplayRows<TileObject, TileObjectValues, long, (int, int, int, long)> _objects = new(
        static region => region.Objects, static item => item.MarkValues(), static item => item.Slot, static row => row.Id, TileEditRows.ObjectKey, TileEditRows.Same,
        TileEditRows.Create, TileEditRows.Apply, static (key, row) => TileEditConflicts.Object(key, row.Id));
    private readonly TileReplayRows<TileMarker, TileMarkerValues, string, (int, int, int, string)> _markers = new(
        static region => region.Markers, static item => item.MarkValues(), static item => item.Slot, static row => TileFileText.Spelling(row.Name), TileEditRows.MarkerKey, TileEditRows.Same,
        TileEditRows.Create, TileEditRows.Apply, static (key, row) => TileEditConflicts.Marker(key, row.Name));
    private readonly TileChangeParts.Replay? _parts;
    private HashSet<long>? _repairIds;
    private int _incomingObjects;

    internal static void Run(TileWorldChange change, TileWorldDocument document, bool forward)
    {
        var replay = new TileChangeReplay(change, document, forward, matchesOnly: false);
        if (change.HasChanges) replay.Apply();
    }

    internal static void CheckAfter(TileWorldChange change, TileWorldDocument document) =>
        _ = new TileChangeReplay(change, document, forward: false, matchesOnly: true);

    private TileChangeReplay(TileWorldChange change, TileWorldDocument world, bool forward, bool matchesOnly)
    {
        if (!ReferenceEquals(change.Document, world)) throw new ArgumentException("The edit belongs to another world.", nameof(world));
        _world = world;
        _change = change;
        _forward = forward;

        CheckResidency();
        CheckRegions(matchesOnly);
        _objects.CheckGroups(world, change.ObjectGroups, forward);
        _markers.CheckGroups(world, change.MarkerGroups, forward);
        _objects.Check(world, change.Objects, forward, matchesOnly);
        _markers.Check(world, change.Markers, forward, matchesOnly);
        if (change.Parts is { } parts) _parts = new(world, parts, forward, matchesOnly);
        if (matchesOnly) return;
        CheckPlanes();
        CheckKeys();
    }

    private void CheckResidency()
    {
        foreach (var region in _change.Regions)
            if (region.Layers.Length != 0 || Expect(region) is not null) CheckResident(region.Coord);
        foreach (var item in _change.Objects) CheckRowRegions(item.RegionBefore, item.RegionAfter);
        foreach (var marker in _change.Markers) CheckRowRegions(marker.RegionBefore, marker.RegionAfter);
        foreach (var group in _change.ObjectGroups) CheckResident(group.Region);
        foreach (var group in _change.MarkerGroups) CheckResident(group.Region);
    }

    private void CheckRowRegions(RegionCoord? before, RegionCoord? after)
    {
        if (before is { } old) CheckResident(old);
        if (after is { } next && next != before) CheckResident(next);
    }

    private void CheckResident(RegionCoord key)
    {
        if (_world.UnloadedRegionHashes.ContainsKey(key)) throw TileEditConflicts.Unloaded(key);
    }

    private TileRegionMark? Expect(TileRegionChange change) => _forward ? change.Gone?.Content : change.Made;

    private void CheckRegions(bool matchesOnly)
    {
        foreach (var row in _change.Regions)
        {
            var current = _world.GetRegion(row.Coord);
            if (row.Made is null && row.Gone is null)
            {
                if (current is null) throw TileEditConflicts.Region(row.Coord);
                var mark = current.Mark();
                foreach (var layer in row.Layers)
                {
                    if ((uint)layer.Plane >= (uint)mark.Planes.Length) throw TileEditConflicts.Region(row.Coord);
                    TileLayerReplay.Check(_world, current, mark, layer, _forward);
                }
                continue;
            }
            if (Expect(row) is { } expected)
            {
                if (current is null) throw TileEditConflicts.Region(row.Coord);
                if (TileEditRows.CompareRegion(row.Coord, expected, current.Mark()) is { } conflict) throw conflict;
                _remove.Add(row.Coord);
                if (!matchesOnly)
                {
                    _objects.ClaimWhole(current);
                    _markers.ClaimWhole(current);
                }
            }
            else if (current is not null || _world.UnloadedRegionHashes.ContainsKey(row.Coord))
                throw TileEditConflicts.Region(row.Coord);

            if (matchesOnly) continue;
            if (_forward && row.Made is { } made) _add.Add((row.Coord, null, made));
            if (!_forward && row.Gone is { } gone)
            {
                if (gone.Region.World is { } owner && !ReferenceEquals(owner, _world))
                    throw TileEditConflicts.Region(row.Coord);
                _add.Add((row.Coord, gone.Region, gone.Content));
            }
        }
    }

    private void CheckPlanes()
    {
        if (_parts is not { ChangesPlaneCount: true } parts)
        {
            foreach (var (key, _, content) in _add)
                if (content.Planes.Length != _world.PlaneCount) throw TileEditConflicts.Region(key);
            _parts?.CheckFoliagePlanes();
            return;
        }

        foreach (var region in _world.LoadedRegions)
            if (!_remove.Contains(region.Coord) && region.Planes.Length != parts.PlaneCount)
                throw TileEditConflicts.Field(nameof(_world.PlaneCount), region.Coord);
        foreach (var key in _world.UnloadedRegionHashes.Keys)
            throw TileEditConflicts.Field(nameof(_world.PlaneCount), key);
        foreach (var (key, _, content) in _add)
            if (content.Planes.Length != parts.PlaneCount)
                throw TileEditConflicts.Field(nameof(_world.PlaneCount), key);
        parts.CheckFoliagePlanes();
    }

    private void CheckKeys()
    {
        if (!_objects.HasChanges && !_markers.HasChanges && _add.Count == 0) return;
        var ids = new TileReplayKeys<long>();
        var names = new TileReplayKeys<string>();
        if (_change.Objects.Length > 1 && (_forward ? _change.Objects[0].Before is null : _change.Objects[0].After is null))
            ids.Reserve(_change.Objects.Length);
        _objects.CountIncoming(ids);
        _markers.CountIncoming(names);
        foreach (var (key, _, content) in _add)
        {
            foreach (var row in content.Objects.Values) ids.Add(row.Id, key);
            foreach (var row in content.Markers.Values) names.Add(TileFileText.Spelling(row.Name), key);
        }
        if (!ids.Any && !names.Any) return;
        HashSet<long>? scan = null;
        foreach (long id in ids.Keys)
        {
            _incomingObjects++;
            if (!_world.TryReadCompleteObjectIndex(id, out var indexed))
            {
                (scan ??= []).Add(id);
                continue;
            }
            if (indexed is { } entry && !_remove.Contains(entry.Region.Coord) &&
                !_objects.Removes(entry.Region, entry.Item)) ids.Retain(id, entry.Region.Coord);
        }
        _repairIds = scan;
        if (scan is not null)
            foreach (var region in _world.LoadedRegions)
            {
                if (_remove.Contains(region.Coord)) continue;
                foreach (var item in region.Objects.Items)
                    if (scan.Contains(item.Id) && !_objects.Removes(region, item)) ids.Retain(item.Id, region.Coord);
            }
        RetainMarkers(names);
        var memory = _world.EditMemory!;
        memory.CountUnloaded(ids, names);
        memory.CountBrought(ids, names);
        ids.Check(TileEditConflicts.Object);
        names.Check(TileEditConflicts.Marker);
    }

    private void RetainMarkers(TileReplayKeys<string> names)
    {
        foreach (string name in names.Keys)
        {
            int count = 0;
            TileRegion? last = null;
            foreach (var region in _world.MarkerDirectory.Holding(_world, name))
            {
                if (_remove.Contains(region.Coord)) continue;
                foreach (var marker in region.Markers.Items)
                {
                    if (TileFileText.Spelling(marker.Name) != name || _markers.Removes(region, marker)) continue;
                    count++;
                    if (last is null || last.JoinedAt < region.JoinedAt) last = region;
                }
            }
            if (last is not null) names.Retain(name, last.Coord, count);
        }
    }

    private void Apply()
    {
        using var step = TileWorldStep.Begin(_world);
        using var indexing = _world.IndexingObjects();
        if (_incomingObjects != 0) _world.ReserveObjectIndex(_incomingObjects);
        for (int i = 0; i < _add.Count; i++)
        {
            var (key, instance, content) = _add[i];
            var region = instance ?? new TileRegion(key, content.Planes.Length);
            _add[i] = (key, region, content);
            _objects.PlaceWhole(region, content.Objects);
            _markers.PlaceWhole(region, content.Markers);
        }
        _objects.ForEachClaim(item => DropIndex(item));
        _objects.Remove();
        _markers.Remove();
        foreach (var region in _remove) _world.DeleteRegion(region);
        _parts?.Apply();
        foreach (var (_, region, content) in _add) PutBackRegion(region!, content);
        foreach (var row in _change.Regions)
        {
            if (row.Layers.Length == 0) continue;
            var region = _world.GetRegion(row.Coord)!;
            foreach (var layer in row.Layers) TileLayerReplay.Apply(region, layer, _forward);
        }
        _objects.Insert(_world.SetObjectIndex, _world.SetObjectIndexRows);
        _markers.Insert();
        if (_repairIds is { Count: > 0 } repair)
            foreach (var region in _world.LoadedRegions)
                foreach (var item in region.Objects.Items)
                    if (repair.Contains(item.Id)) _world.SetObjectIndex(region, item);
        AdvanceObjectIds();
        step.Keep();
    }

    private void DropIndex(TileObject item)
    {
        NoteIndexRepair(item.Id);
        _world.DropObjectIndex(item.Id);
    }

    private void NoteIndexRepair(long id)
    {
        if (!_world.CanTrustObjectIndex(id)) (_repairIds ??= []).Add(id);
    }

    private void PutBackRegion(TileRegion region, TileRegionMark content)
    {
        _world.RestoreRegion(region);
        for (int p = 0; p < content.Planes.Length; p++)
        {
            var plane = region.Plane(p);
            var blocks = content.Planes[p].Blocks;
            for (int l = 0; l < blocks.Length; l++) plane.Install(l, blocks[l]);
        }
        foreach (var item in region.Objects.Items) DropIndex(item);
        region.Objects.Clear();
        region.Markers.Clear();
        region.Dirty = true;
    }

    private void AdvanceObjectIds()
    {
        long next = _world.NextObjectId;
        foreach (var row in _change.Objects)
            if ((_forward ? row.After : row.Before) is { } value && value.Id >= next)
                next = value.Id == long.MaxValue ? long.MaxValue : value.Id + 1;
        foreach (var (_, _, content) in _add)
            foreach (var value in content.Objects.Values)
                if (value.Id >= next) next = value.Id == long.MaxValue ? long.MaxValue : value.Id + 1;
        foreach (var group in _change.ObjectGroups)
        {
            var rows = _forward ? group.After : group.Before;
            if (rows.Length == 0) continue;
            long id = rows[0].Id;
            if (id >= next) next = id == long.MaxValue ? long.MaxValue : id + 1;
        }
        if (next != _world.NextObjectId) _world.NextObjectId = next;
    }
}
