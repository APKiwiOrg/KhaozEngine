using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Water;
using CellEntry = (long X, long Z, int Edge);

namespace KhaozEngine.MapDoc.Render3D;

internal sealed class MapTerrainFeatherIndex
{
    const int SmallOutline = 4;
    const double Reach = .25;
    const double CoordinateLimit = 1L << 40;
    const int EntryBytes = 24;
    readonly CellEntry[] _entries;

    MapTerrainFeatherIndex(CellEntry[] entries) => _entries = entries;

    internal bool TryCandidates(MapWideXz point, out ReadOnlySpan<CellEntry> candidates)
    {
        candidates = default;
        if (!TryCell(point, out long x, out long z)) return false;
        int first = ~Array.BinarySearch(_entries, (x, z, -1));
        int end = first;
        while (end < _entries.Length && _entries[end].X == x && _entries[end].Z == z) end++;
        candidates = _entries.AsSpan(first, end - first);
        return true;
    }

    static bool TryCell(MapWideXz point, out long x, out long z)
    {
        double px = point.X.ToDouble(), pz = point.Z.ToDouble();
        x = z = 0;
        if (!Indexable(px) || !Indexable(pz)) return false;
        x = (long)Math.Floor(px);
        z = (long)Math.Floor(pz);
        return true;
    }

    static bool Indexable(double coordinate) => Math.Abs(coordinate) <= CoordinateLimit;

    static bool TryBounds(MapTerrainPaint.Edge edge, out (long MinX, long MaxX, long MinZ, long MaxZ) bounds)
    {
        double ax = edge.A.X.ToDouble(), az = edge.A.Z.ToDouble();
        double bx = edge.B.X.ToDouble(), bz = edge.B.Z.ToDouble();
        bounds = default;
        if (!Indexable(ax) || !Indexable(az) || !Indexable(bx) || !Indexable(bz)) return false;
        // Below 2^40 m, 64 * 2^-52 * 2^40 = 1/64 m bounds coordinate, residual and cell bound rounding together.
        bounds = ((long)Math.Floor(Math.Min(ax, bx) - Reach), (long)Math.Floor(Math.Max(ax, bx) + Reach),
            (long)Math.Floor(Math.Min(az, bz) - Reach), (long)Math.Floor(Math.Max(az, bz) + Reach));
        return true;
    }

    static MapTerrainFeatherIndex? Create(IReadOnlyList<MapTerrainPaint.Edge> edges, ref long bytes)
    {
        const int ArrayAndIndexBytes = 128;
        long available = Math.Min(Array.MaxLength, (bytes - ArrayAndIndexBytes) / EntryBytes);
        if (available < edges.Count) return null;
        int count = 0;
        foreach (var edge in edges)
        {
            if (!TryBounds(edge, out var bounds)) return null;
            long width = bounds.MaxX - bounds.MinX + 1;
            long height = bounds.MaxZ - bounds.MinZ + 1;
            if (width > (available - count) / height) return null;
            count += (int)(width * height);
        }

        bytes -= ArrayAndIndexBytes + EntryBytes * (long)count;
        var entries = new CellEntry[count];
        int next = 0;
        for (int i = 0; i < edges.Count; i++)
        {
            TryBounds(edges[i], out var bounds);
            for (long x = bounds.MinX; x <= bounds.MaxX; x++)
                for (long z = bounds.MinZ; z <= bounds.MaxZ; z++)
                    entries[next++] = (x, z, i);
        }
        Array.Sort(entries);
        return new(entries);
    }

    internal struct Cache(long workspaceBytes)
    {
        // The cache lives only during Build. At most 128 of the 1,280 reserved bytes per face fund it.
        long _remaining = workspaceBytes / 10;
        Dictionary<IReadOnlyList<MapTerrainPaint.Edge>, MapTerrainFeatherIndex?>? _outlines;

        internal MapTerrainFeatherIndex? For(IReadOnlyList<MapTerrainPaint.Edge> edges)
        {
            if (edges.Count <= SmallOutline) return null;
            if (_outlines is not null && _outlines.TryGetValue(edges, out var index)) return index;
            const int CacheEntryBytes = 256;
            if (_remaining < CacheEntryBytes) return null;
            _remaining -= CacheEntryBytes;
            _outlines ??= new(ReferenceEqualityComparer.Instance);
            return _outlines[edges] = Create(edges, ref _remaining);
        }
    }

    internal sealed class Work
    {
        [ThreadStatic] static Work? t_current;
        internal static Work? Current => t_current;
        internal bool FullOutlineForTests { get; init; }
        internal long Samples;
        internal long Distances;
        internal IDisposable ObserveForTests() => new Observation(this);

        sealed class Observation : IDisposable
        {
            readonly Work? _previous = t_current;
            internal Observation(Work current) => t_current = current;
            public void Dispose() => t_current = _previous;
        }
    }
}
