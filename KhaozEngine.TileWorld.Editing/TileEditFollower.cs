using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Stages derived collision and renderer work for one history call.</summary>
sealed class TileEditFollower : ITileEditFollower, IDisposable
{
    readonly TileEditingDocument _editing;
    readonly List<TileDirtyRect> _pending;
    readonly TileRebuildAreas _areas = new();
    TileBakeAdapter.Edit? _edit;
    bool _asked, _accepted, _completed;
    int _regionMargin;

    internal TileEditFollower(TileEditingDocument editing, List<TileDirtyRect> pending)
    {
        _editing = editing;
        _pending = pending;
        editing.Collision.Hold(true);
    }

    public IReadOnlyList<TileDirtyRect> PreparedAreas => _areas.Ordered;

    public void Prepare(IReadOnlyList<TileDirtyRect> named, TileEditRecord record, TileEditRecord? previous = null)
    {
        if (_areas.Ordered.Count == 0)
            foreach (TileDirtyRect area in named)
            {
                RequirePlane(area.Plane);
                if (!area.Rect.IsEmpty) _areas.AddNamed(area);
            }

        _edit?.Dispose();
        _edit = null;
        _regionMargin = 0;
        AddRecord(record);
        if (previous is not null && !ReferenceEquals(record, previous)) AddRecord(previous);

        var ordered = _areas.Ordered;
        if (ordered.Count == 0) return;
        _pending.EnsureCapacity(checked(_pending.Count + ordered.Count));
        var dirty = new (TileRect Rect, int Plane)[ordered.Count];
        int solid = 0;
        for (int i = 0; i < ordered.Count; i++)
        {
            TileDirtyRect area = ordered[i];
            if (area.FoliageLayerId is null) dirty[solid++] = (area.Rect, area.Plane);
        }
        if (solid == 0) return;
        _asked = true;
        _edit = TileBakeAdapter.Stage(_editing.Document, _editing.Catalogs, _editing.Collision, dirty.AsSpan(0, solid));
    }

    void AddRecord(TileEditRecord record)
    {
        if (record.Change is not { } change)
        {
            foreach (TileEditRecord part in record.Parts) AddRecord(part);
            return;
        }

        var areas = change.Areas(_editing.Document);
        for (int i = 0; i < areas.Count; i++)
        {
            TileChangedArea area = areas[i];
            AddArea(area.Objects ? area.Rect.Expand(RegionMargin()) : area.Rect, area.Plane);
        }
        if (change.Parts is { } parts)
            foreach (var layer in TileChangeParts.ChangedFoliage(parts.FoliageBefore, parts.FoliageAfter))
                foreach (TileDirtyRect area in TileFoliageAreas.Extents(layer.Before, layer.After, _editing.Document.TileSize))
                    _areas.AddDerived(area with { FoliageLayerId = (layer.After ?? layer.Before)!.Id });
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
        _areas.AddDerived(new(rect, plane));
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
        _edit?.Exchange();
        _accepted = true;
        _pending.AddRange(_areas.Ordered);
    }

    public void Complete() => _completed = true;

    public void Dispose()
    {
        try
        {
            if (_accepted && !_completed) TakeBack();
            else if (_completed && _asked) TileNativeWorld.Of(_editing.Document).ShowCompletedStep(_editing.Catalogs);
        }
        finally
        {
            _edit?.Dispose();
            _editing.Collision.Hold(false);
        }
    }

    void TakeBack()
    {
        _pending.RemoveRange(_pending.Count - _areas.Ordered.Count, _areas.Ordered.Count);
        _edit?.Exchange();
    }

    void RequirePlane(int plane)
    {
        if ((uint)plane >= (uint)_editing.Collision.PlaneCount)
            throw new ArgumentOutOfRangeException(nameof(plane), plane, "The collision map does not have this plane.");
    }
}
