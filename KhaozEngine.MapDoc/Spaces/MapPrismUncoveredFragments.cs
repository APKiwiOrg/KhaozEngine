using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.MapDoc.Spaces;

/// <summary>Owns uncovered polygon replacements through their final containment consumer.</summary>
internal sealed class MapPrismUncoveredFragments : IDisposable
{
    const long RowBytes = 384;
    readonly record struct Fragment(IReadOnlyList<MapWideXz> Polygon, MapWaterPolygons.Bounds Bounds)
    {
        internal Fragment(IReadOnlyList<MapWideXz> polygon) : this(polygon, MapWaterPolygons.Bounds.Of(polygon)) { }
    }

    readonly MapPreparationReservation? _workspace = MapPrismValidationWorkspace.Admission?.Workspace();
    readonly IReadOnlyList<MapWideXz> _source;
    List<Fragment> _fragments;
    internal int Count => _fragments.Count;
    internal IEnumerable<IReadOnlyList<MapWideXz>> Polygons => _fragments.Select(fragment => fragment.Polygon);
    internal bool HasUncovered => _fragments.Any(fragment => MapOccupiedPartitions.Positive(fragment.Polygon));

    internal MapPrismUncoveredFragments(IReadOnlyList<MapWideXz> polygon)
    {
        _source = polygon;
        try
        {
            _workspace?.Reserve(128 + RowBytes);
            _fragments = new List<Fragment>(1) { new(polygon) };
        }
        catch { _workspace?.Dispose(); throw; }
        MapPrismValidationWorkspace.Candidates(Count, uncovered: true);
    }

    internal void Subtract(IReadOnlyList<MapWideXz> parent, MapWaterPolygons.Bounds bounds, MapPrismFragmentWork work)
    {
        if (Count == 0) return;
        long startingBytes = _workspace?.Bytes ?? 0;
        _workspace?.Reserve(checked(128 + RowBytes * Count));
        try
        {
            var next = new List<Fragment>(Count);
            foreach (var remaining in _fragments)
            {
                work.CheckBounds();
                if (!remaining.Bounds.OverlapsOpen(bounds))
                {
                    next.Add(remaining);
                    continue;
                }
                work.Clip(remaining.Polygon.Count, parent.Count);
                _workspace?.Reserve(checked(parent.Count * (RowBytes + 256L * (remaining.Polygon.Count + parent.Count))));
                foreach (var piece in MapOccupiedPartitions.Difference(remaining.Polygon, parent))
                    next.Add(new(piece));
            }
            if (_workspace is not null)
            {
                long inventory = checked(128 + next.Sum(fragment => RowBytes +
                    (ReferenceEquals(fragment.Polygon, _source) ? 0 : 256L * fragment.Polygon.Count)));
                if (inventory > _workspace.Bytes)
                    throw new InvalidOperationException("Uncovered fragment storage exceeds its admitted replacement.");
                if (_workspace.Bytes > inventory) _workspace.Release(_workspace.Bytes - inventory);
            }
            _fragments = next;
        }
        catch
        {
            if (_workspace is not null) _workspace.Release(_workspace.Bytes - startingBytes);
            throw;
        }
        MapPrismValidationWorkspace.Candidates(Count, uncovered: true);
    }

    public void Dispose() { _fragments.Clear(); _workspace?.Dispose(); }
}
