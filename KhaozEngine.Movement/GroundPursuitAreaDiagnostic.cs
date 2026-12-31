using System.Numerics;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>Distinguishes an additional area refusal from a route already refused by the baked profile.</summary>
internal static class GroundPursuitAreaDiagnostic
{
    internal static GroundPursuitDetail Classify(GroundNavigation? navigation, Vector3 feet, NavGoalRegion goal,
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
            return GroundPursuitRoute.Validate(path, source.Map.Routes, goal, feet, source.AllowsSegment, out _) ==
                GroundPursuitDetail.None && path.IsCurrent ? GroundPursuitDetail.ExcludedArea : detail;
        }
        finally
        {
            path.LetGo();
        }
    }
}
