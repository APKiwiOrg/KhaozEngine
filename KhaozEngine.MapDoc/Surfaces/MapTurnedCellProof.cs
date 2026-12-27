using System;
using KhaozEngine.MapDoc.Prefabs;

namespace KhaozEngine.MapDoc.Surfaces;

/// <summary>Proves that one turned cell holds a point and that asking its eight neighbours could not refuse.</summary>
internal static class MapTurnedCellProof
{
    // In cell units. A frozen corner or the turn back is off by under a micrometre, this margin is 15 at the least.
    internal const double EdgeMargin = 1.0 / 1024;
    internal const double MinimumCellMetres = 1.0 / 64;
    // One metre inside the freeze limit, far above the rounding of the reach.
    const double MaximumReach = MapResourceTransform.MaxCoordinateMetres - 1;

    internal static bool Holds(MapLatticeFrame frame, MapEffectiveTransform pose, double turnedX, double turnedZ)
    {
        double column = Math.Floor(turnedX), row = Math.Floor(turnedZ);
        double cell = pose.Scale * frame.CellUnitMetres.Exact().ToDouble();
        // No corner of the nine cells lies further from the pose's origin on either axis.
        double reach = cell * (Math.Abs(column) + Math.Abs(row) + 4);
        return cell >= MinimumCellMetres && double.IsFinite(pose.Y) &&
            Inside(turnedX - column) && Inside(turnedZ - row) &&
            Math.Abs(pose.X) + reach <= MaximumReach && Math.Abs(pose.Z) + reach <= MaximumReach;

        static bool Inside(double fraction) => fraction >= EdgeMargin && fraction <= 1 - EdgeMargin;
    }
}
