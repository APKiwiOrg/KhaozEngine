using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Stages derived collision and renderer work for one history call.</summary>
sealed class TileEditFollower : ITileEditFollower, IDisposable
{
    readonly TileEditingDocument _editing;
    readonly List<TileDirtyRect> _pending;
    readonly List<TileDirtyRect> _areas = [];
    TileCollisionDraft? _draft;
    int _regionMargin;

    internal TileEditFollower(TileEditingDocument editing, List<TileDirtyRect> pending)
    {
        _editing = editing;
        _pending = pending;
        TileCollisionMapHold.Hold(editing.Collision, true);
    }

    public void Prepare(IReadOnlyList<TileDirtyRect> named, TileEditRecord record, TileEditRecord? previous = null)
    {
        if (_areas.Count == 0)
            foreach (TileDirtyRect area in named)
            {
                RequirePlane(area.Plane);
                if (!area.Rect.IsEmpty) _areas.Add(area);
            }

        _regionMargin = 0;
        AddRecord(record);
        if (previous is not null && !ReferenceEquals(record, previous)) AddRecord(previous);

        if (_areas.Count == 0) return;
        _draft = new(_editing.Collision, [.. _areas.Select(area => (area.Rect, area.Plane))]);
        _draft.Rebake(_editing.Document, _editing.Catalogs);
        _draft.Reserve();
        _pending.EnsureCapacity(checked(_pending.Count + _areas.Count));
    }

    void AddRecord(TileEditRecord record)
    {
        if (record.Change is not { } change)
        {
            foreach (TileEditRecord part in record.Parts) AddRecord(part);
            return;
        }

        foreach (TileChangedArea area in change.Areas(_editing.Document))
            AddArea(area.Objects ? area.Rect.Expand(RegionMargin()) : area.Rect, area.Plane);
        foreach (var row in change.Objects)
        {
            if (row.Before is { } before && row.RegionBefore is RegionCoord from) AddObject(before, from);
            if (row.After is { } after && row.RegionAfter is RegionCoord to) AddObject(after, to);
        }
        foreach (var group in change.ObjectGroups)
        {
            foreach (var row in group.Before) AddObject(row, group.Region);
            foreach (var row in group.After) AddObject(row, group.Region);
        }
    }

    void AddObject(TileObjectValues values, RegionCoord region)
    {
        var archetype = _editing.Catalogs.Archetype(values.ArchetypeId);
        TileRect rect = archetype is null ? TileChangeRecorder.RegionArea(region) :
            TileFootprint.Of(archetype, values.X, values.Z, values.Rotation);
        AddArea(rect, values.Plane);
    }

    void AddArea(TileRect rect, int plane)
    {
        RequirePlane(plane);
        if (rect.IsEmpty) return;
        foreach (TileDirtyRect existing in _areas)
            if (existing.Plane == plane && Covers(existing.Rect, rect)) return;
        _areas.Add(new(rect, plane));
    }

    int RegionMargin()
    {
        if (_regionMargin != 0) return _regionMargin;
        int margin = 1;
        foreach (var archetype in _editing.Catalogs.ArchetypeValues)
            margin = Math.Max(margin, Math.Max(archetype.SizeX, archetype.SizeZ));
        return _regionMargin = margin;
    }

    public void Accept()
    {
        _draft?.Install();
        _pending.AddRange(_areas);
    }

    public void Dispose() => TileCollisionMapHold.Hold(_editing.Collision, false);

    void RequirePlane(int plane)
    {
        if ((uint)plane >= (uint)_editing.Collision.PlaneCount)
            throw new ArgumentOutOfRangeException(nameof(plane), plane, "The collision map does not have this plane.");
    }

    static bool Covers(TileRect outer, TileRect inner) =>
        outer.X <= inner.X && outer.Z <= inner.Z && outer.X1 >= inner.X1 && outer.Z1 >= inner.Z1;
}
