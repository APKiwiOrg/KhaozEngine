using System.Numerics;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>Distinguishes an additional area refusal from a route already refused by the baked profile.</summary>
internal static class GroundPursuitAreaDiagnostic
{
    /// <summary>Names the reason of a refusal, which counts when the map is still the one it was asked on.</summary>
    internal static GroundPursuitDetail Classify(GroundNavigation? navigation, long asked, Vector3 feet, NavGoalRegion goal,
        float radius, PathQueryBudget budget, GroundPursuitDetail detail)
    {
        if (detail is GroundPursuitDetail.MapNotLoaded or GroundPursuitDetail.MapChanged ||
            navigation?.AreaExclusionSource is not { } source) return detail;
        // Only a validated walking route under the original policy witnesses an area-specific refusal.
        // Keep the same bounded query policy, and never steer or admit this diagnostic route.
        var planner = new GroundPlanner(source, straighten: true);
        NavPath path = planner.FindPath(feet, goal, radius, budget);
        try
        {
            bool witnessed = GroundPursuitRoute.Validate(path, source.Map.Routes, goal, feet, source.AllowsSegment, out _) ==
                GroundPursuitDetail.None && path.IsCurrent;
            if (!source.Map.Routes.IsStill(asked)) return GroundPursuitDetail.MapChanged;
            return witnessed ? GroundPursuitDetail.ExcludedArea : detail;
        }
        finally
        {
            path.LetGo();
        }
    }
}
