using KhaozEngine.Diagnostics;
using KhaozEngine.MapDoc.Scene;

namespace KhaozEngine.MapDoc.Foliage;

internal sealed class MapFoliageClearanceWork(int limit = MapFoliageClearanceWork.MaxWork)
{
    internal const string Name = "MaxFoliageClearanceWork";
    internal const int MaxWork = 1_048_576;
    internal const int TargetCost = 32;

    readonly int _limit = System.Math.Min(limit, MaxWork);

    internal int Used { get; private set; }

    internal static int SearchCost(int rows) => 1 + rows / 64;

    internal void Take(int units)
    {
        if (units == 0) return;
        bool refused = units > _limit - Used;
        if (CapacityDemandDiagnostics.IsObserved)
            CapacityDemandDiagnostics.Check(this, "MapFoliageClearanceWork.Take", Name, Used,
                refused ? _limit - Used + 1L : units, _limit, refused);
        if (refused) throw new MapSceneCapacityException(Name, (long)_limit + 1, _limit);
        Used += units;
    }
}
