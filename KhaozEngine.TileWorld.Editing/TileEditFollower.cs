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

    internal TileEditFollower(TileEditingDocument editing, List<TileDirtyRect> pending)
    {
        _editing = editing;
        _pending = pending;
        TileCollisionMapHold.Hold(editing.Collision, true);
    }

    public void Prepare(IReadOnlyList<TileDirtyRect> named, IReadOnlyList<TileChangedArea> changed)
    {
        if (_areas.Count == 0)
            foreach (TileDirtyRect area in named)
            {
                RequirePlane(area.Plane);
                if (!area.Rect.IsEmpty) _areas.Add(area);
            }

        int objectMargin = 0;
        foreach (TileChangedArea area in changed)
        {
            RequirePlane(area.Plane);
            if (area.Rect.IsEmpty) continue;
            if (area.Objects && objectMargin == 0)
                objectMargin = Math.Max(1, _editing.Catalogs.ArchetypeValues
                    .Select(archetype => Math.Max(archetype.SizeX, archetype.SizeZ)).DefaultIfEmpty(1).Max());
            TileRect rect = area.Objects ? area.Rect.Expand(objectMargin) : area.Rect;
            if (!_areas.Any(existing => existing.Plane == area.Plane && Covers(existing.Rect, rect)))
                _areas.Add(new(rect, area.Plane));
        }

        if (_areas.Count == 0) return;
        _draft = new(_editing.Collision, [.. _areas.Select(area => (area.Rect, area.Plane))]);
        _draft.Rebake(_editing.Document, _editing.Catalogs);
        _draft.Reserve();
        _pending.EnsureCapacity(checked(_pending.Count + _areas.Count));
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
