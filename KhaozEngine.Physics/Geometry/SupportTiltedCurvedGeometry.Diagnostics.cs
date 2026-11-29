using System;
using Number = KhaozEngine.Physics.Geometry.SupportCurvedSourceArithmetic.Number;

namespace KhaozEngine.Physics.Geometry;

internal sealed partial class SupportTiltedCurvedGeometry
{
    internal long RootCellCount { get; private set; }
    internal int RootLiveHighWater { get; private set; }
    internal int RootTerminalHighWater { get; private set; }

    /// <summary>Observes root capacity refusal without lending the mutable root solver.</summary>
    internal bool RootCapacityRefusedForTests => _roots.CapacityRefused;

    internal void ResetStatistics()
    {
        RootCellCount = 0; RootLiveHighWater = RootTerminalHighWater = 0;
        _roots.ResetStatistics();
    }

    bool SolveRoots(ReadOnlySpan<Number> polynomial, double low, double high)
    {
        bool complete = _roots.Solve(_arithmetic, polynomial, low, high);
        ObserveRoots();
        return _work.Complete(complete);
    }

    bool SolveRoots(double low, double high, int maximumRoots = SupportCurvedRootRegions.MaximumTerminalCells)
    {
        bool complete = _roots.Solve(this, low, high, maximumRoots);
        ObserveRoots();
        return _work.Complete(complete);
    }

    void ObserveRoots()
    {
        RootCellCount += _roots.EvaluatedCells;
        RootLiveHighWater = Math.Max(RootLiveHighWater, _roots.LiveHighWater);
        RootTerminalHighWater = Math.Max(RootTerminalHighWater, _roots.TerminalCells);
    }
}
