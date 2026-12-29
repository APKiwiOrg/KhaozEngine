using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace KhaozEngine.TileWorld;

internal sealed class TileGroundReadValidation
{
    readonly Dictionary<TileGroundSurfaceAudit, uint[]> _visited = new();
    readonly Dictionary<(int X, int Z, int Plane), TileGroundLiveHeight> _sharedHeights = new();
    readonly Dictionary<(int X, int Z, int Plane), TileGroundSurfaceAudit.Topology> _sharedTopology = new();
    HashSet<(TileGroundSurfaceAudit Audit, long Index)>? _stale;

    internal int Reads { get; private set; }

    internal bool IsStale(TileGroundSurfaceAudit audit, long index) => _stale?.Contains((audit, index)) == true;

    internal void MarkStale(TileGroundSurfaceAudit audit, long index) => (_stale ??= new()).Add((audit, index));

    internal bool HeightCurrent(TileWorldDocument document, in TileGroundHeightWitness witness)
    {
        if (witness.X % TileRegion.Size != 0 && witness.Z % TileRegion.Size != 0)
        {
            Reads++;
            return witness.IsCurrent(document);
        }
        var key = (witness.X, witness.Z, witness.RequestedPlane);
        ref TileGroundLiveHeight live = ref CollectionsMarshal.GetValueRefOrAddDefault(_sharedHeights, key, out bool found);
        if (!found)
        {
            Reads++;
            live = TileGroundLiveHeight.Read(document, key.X, key.Z, key.RequestedPlane);
        }
        return live.Matches(witness);
    }

    internal TileGroundSurfaceAudit.Topology Topology(TileWorldDocument document, TileWorldCatalogs catalogs,
        int x, int z, int plane)
    {
        if (!NearRegionBoundary(x) && !NearRegionBoundary(z))
        {
            Reads++;
            return TileGroundSurfaceAudit.Topology.Read(document, catalogs, x, z, plane);
        }
        ref TileGroundSurfaceAudit.Topology live = ref CollectionsMarshal.GetValueRefOrAddDefault(_sharedTopology,
            (x, z, plane), out bool found);
        if (!found)
        {
            Reads++;
            live = TileGroundSurfaceAudit.Topology.Read(document, catalogs, x, z, plane);
        }
        return live;
    }

    static bool NearRegionBoundary(int coordinate)
    {
        int local = RegionCoord.FloorMod(coordinate, TileRegion.Size);
        return local < TileGroundMesher.CoarsestCellSize || local >= TileRegion.Size - TileGroundMesher.CoarsestCellSize;
    }

    internal uint[] Visited(TileGroundSurfaceAudit audit)
    {
        if (!_visited.TryGetValue(audit, out uint[]? words))
            _visited.Add(audit, words = new uint[audit.ValidationWordCount]);
        return words;
    }
}
