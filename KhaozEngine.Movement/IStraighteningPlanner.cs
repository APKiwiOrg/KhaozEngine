using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>A planner that straightens its routes and can hand a mover one raw route instead.</summary>
internal interface IStraighteningPlanner : IRegionPathPlanner
{
    /// <summary>The path most recently returned when it dropped at least one waypoint, else null.</summary>
    NavPath? LastStraightened { get; }

    /// <summary>The next plan returns the raw route. The plan after it straightens again.</summary>
    void FallBackOnce();
}
