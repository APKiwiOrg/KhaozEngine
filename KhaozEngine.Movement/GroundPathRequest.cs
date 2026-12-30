using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>A region question of one profile, spread over several owner calls.</summary>
internal sealed class GroundPathRequest(GroundPlanningWorkspaces pool, GroundPlanner planner, Vector3 start,
    NavGoalRegion goal, PathQueryBudget budget, bool straighten) : NavNativePathRequest(pool, start)
{
    private protected override bool SharesStart(Vector3 start, Vector3 feet) => planner.Navigation.SharesStart(start, feet);

    private protected override (NavNativeHandle View, NavNativeQuery Query) Freeze(Vector3 start)
    {
        GroundNavigation navigation = planner.Navigation;
        return (navigation.NativeView, navigation.ToRegion(start, goal, budget, straighten));
    }

    private protected override void Finished(NavPath path, in khaoz_nav_answer answer)
        => planner.Record(answer.straightened != 0 ? path : null);
}
