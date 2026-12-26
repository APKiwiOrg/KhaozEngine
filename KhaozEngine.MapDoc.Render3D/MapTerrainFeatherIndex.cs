using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Scene;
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

    static MapTerrainFeatherIndex? Create(Outline edges, long bytes, MapPreparationLedger.OptionalWorkspace workspace)
    {
        const int ArrayAndIndexBytes = 128;
        long available = Math.Min(Array.MaxLength, (bytes - ArrayAndIndexBytes) / EntryBytes);
        if (available < edges.Count) return null;
        var work = Work.Current;
        int count = 0;
        foreach (var edge in edges)
        {
            if (work is not null) work.IndexEdges++;
            if (!TryBounds(edge, out var bounds)) return null;
            long width = bounds.MaxX - bounds.MinX + 1;
            long height = bounds.MaxZ - bounds.MinZ + 1;
            if (width > (available - count) / height) return null;
            count += (int)(width * height);
        }

        if (!workspace.TryReserve(ArrayAndIndexBytes + EntryBytes * (long)count)) return null;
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

    internal sealed class Outline : List<MapTerrainPaint.Edge>
    {
        internal bool IndexAttempted;
        internal MapTerrainFeatherIndex? Index;
    }

    internal sealed class Cache : IDisposable
    {
        readonly MapSceneAdmission _admission;
        readonly IReadOnlyDictionary<MapTerrainPaint.FeatherKey, IReadOnlyList<MapTerrainPaint.Edge>> _boundaries;
        MapPreparationLedger.OptionalWorkspace? _workspace;
        bool _opened;

        internal Cache(MapSceneAdmission admission,
            IReadOnlyDictionary<MapTerrainPaint.FeatherKey, IReadOnlyList<MapTerrainPaint.Edge>> boundaries)
        {
            _admission = admission;
            _boundaries = boundaries;
        }

        internal MapTerrainFeatherIndex? For(IReadOnlyList<MapTerrainPaint.Edge> edges)
        {
            if (edges is not Outline outline || outline.Count <= SmallOutline) return null;
            if (!_opened)
            {
                _opened = true;
                _workspace = _admission.OptionalWorkspace(Discard);
            }
            if (_workspace is not { Active: true } workspace) return null;
            if (!outline.IndexAttempted)
            {
                outline.IndexAttempted = true;
                outline.Index = Create(outline, _admission.RemainingPreparedBytes - workspace.Bytes, workspace);
            }
            return outline.Index;
        }

        void Discard()
        {
            foreach (var boundary in _boundaries.Values)
                if (boundary is Outline outline) outline.Index = null;
        }

        public void Dispose() => _workspace?.Dispose();
    }

    internal sealed class Work
    {
        [ThreadStatic] static Work? t_current;
        internal static Work? Current => t_current;
        internal bool FullOutlineForTests { get; set; }
        internal long Samples;
        internal long Distances;
        internal long IndexEdges;
        internal Action<Work>? PartBuiltForTests { get; init; }
        internal IDisposable ObserveForTests() => new Observation(this);

        sealed class Observation : IDisposable
        {
            readonly Work? _previous = t_current;
            internal Observation(Work current) => t_current = current;
            public void Dispose() => t_current = _previous;
        }
    }
}
