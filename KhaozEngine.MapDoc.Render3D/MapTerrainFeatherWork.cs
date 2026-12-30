using KhaozEngine.Diagnostics;
using KhaozEngine.MapDoc.Scene;

namespace KhaozEngine.MapDoc.Render3D;

internal sealed class MapTerrainFeatherWork(long limit = MapTerrainFeatherWork.Limit)
{
    internal const long Limit = 2_097_152;
    internal const string Budget = "MaxTerrainFeatherEdgeChecks";
    long _charged;

    internal void Charge(int edges)
    {
        long next = _charged + edges;
        if (CapacityDemandDiagnostics.Check(this, "MapTerrainFeatherWork.Charge", Budget, _charged, edges, limit,
            next > limit, CapacityDemandLifetime.Cumulative))
            throw new MapSceneCapacityException(Budget, next, limit);
        _charged = next;
    }
}
