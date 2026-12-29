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
    const int FinestCellsPerMetre = 8;
    const double CoordinateLimit = 1L << 40;
    const int EntryBytes = 24;
    readonly CellEntry[] _entries;
    readonly int _cellsPerMetre;

    MapTerrainFeatherIndex(CellEntry[] entries, int cellsPerMetre)
    {
        _entries = entries;
        _cellsPerMetre = cellsPerMetre;
    }

    internal bool TryCandidates(MapWideXz point, out ReadOnlySpan<CellEntry> candidates)
    {
        candidates = default;
        if (!TryCell(point, out long x, out long z)) return false;
        int first = ~Array.BinarySearch(_entries, (x, z, -1));
        int end = ~Array.BinarySearch(_entries, (x, z, int.MaxValue));
        candidates = _entries.AsSpan(first, end - first);
        return true;
    }

    bool TryCell(MapWideXz point, out long x, out long z)
    {
        double px = point.X.ToDouble(), pz = point.Z.ToDouble();
        x = z = 0;
        if (!Indexable(px) || !Indexable(pz)) return false;
        x = Cell(px, _cellsPerMetre);
        z = Cell(pz, _cellsPerMetre);
        return true;
    }

    static long Cell(double coordinate, int cellsPerMetre) => (long)Math.Floor(coordinate * cellsPerMetre);

    static bool Indexable(double coordinate) => Math.Abs(coordinate) <= CoordinateLimit;

    static bool TryBounds(MapTerrainPaint.Edge edge, int cellsPerMetre, out (long MinX, long MaxX, long MinZ, long MaxZ) bounds)
    {
        double ax = edge.A.X.ToDouble(), az = edge.A.Z.ToDouble();
        double bx = edge.B.X.ToDouble(), bz = edge.B.Z.ToDouble();
        bounds = default;
        if (!Indexable(ax) || !Indexable(az) || !Indexable(bx) || !Indexable(bz)) return false;
        // Below 2^40 m, 64 * 2^-52 * 2^40 = 1/64 m bounds coordinate, residual and cell bound rounding together.
        bounds = (Cell(Math.Min(ax, bx) - Reach, cellsPerMetre), Cell(Math.Max(ax, bx) + Reach, cellsPerMetre),
            Cell(Math.Min(az, bz) - Reach, cellsPerMetre), Cell(Math.Max(az, bz) + Reach, cellsPerMetre));
        return true;
    }

    static MapTerrainFeatherIndex? Create(Outline edges, long bytes, MapPreparationLedger.OptionalWorkspace workspace)
    {
        const int ArrayAndIndexBytes = 128;
        long available = Math.Min(Array.MaxLength, (bytes - ArrayAndIndexBytes) / EntryBytes);
        if (available < edges.Count) return null;
        int cellsPerMetre = FinestCellsPerMetre;
        int count;
        while ((count = CountEntries(edges, cellsPerMetre, available)) < 0)
        {
            if (count == int.MinValue || cellsPerMetre == 1) return null;
            cellsPerMetre /= 2;
        }
        if (!workspace.TryReserve(ArrayAndIndexBytes + EntryBytes * (long)count)) return null;
        var entries = new CellEntry[count];
        int next = 0;
        for (int i = 0; i < edges.Count; i++)
        {
            TryBounds(edges[i], cellsPerMetre, out var bounds);
            for (long x = bounds.MinX; x <= bounds.MaxX; x++)
                for (long z = bounds.MinZ; z <= bounds.MaxZ; z++)
                    entries[next++] = (x, z, i);
        }
        Array.Sort(entries);
        return new(entries, cellsPerMetre);
    }

    static int CountEntries(Outline edges, int cellsPerMetre, long available)
    {
        var work = Work.Current;
        int count = 0;
        foreach (var edge in edges)
        {
            if (work is not null) work.IndexEdges++;
            if (!TryBounds(edge, cellsPerMetre, out var bounds)) return int.MinValue;
            long width = bounds.MaxX - bounds.MinX + 1;
            long height = bounds.MaxZ - bounds.MinZ + 1;
            if (width > (available - count) / height) return -1;
            count += (int)(width * height);
        }
        return count;
    }

    internal sealed class Outline : List<MapTerrainPaint.Edge>
    {
        internal bool IndexAttempted;
        internal MapTerrainFeatherIndex? Index;
    }

    internal sealed class Cache : IDisposable
    {
        readonly MapSceneAdmission _admission;
        internal MapTerrainFeatherWork EdgeWork { get; }
        readonly IReadOnlyDictionary<MapTerrainPaint.FeatherKey, IReadOnlyList<MapTerrainPaint.Edge>> _boundaries;
        MapPreparationLedger.OptionalWorkspace? _workspace;
        bool _opened;

        internal Cache(MapSceneAdmission admission,
            IReadOnlyDictionary<MapTerrainPaint.FeatherKey, IReadOnlyList<MapTerrainPaint.Edge>> boundaries,
            long maxEdgeChecks = MapTerrainFeatherWork.Limit)
        {
            EdgeWork = new(maxEdgeChecks);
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
