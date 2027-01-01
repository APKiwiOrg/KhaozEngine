using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>A question to the whole map of one profile, spread over several owner calls.</summary>
internal sealed class GroundPathRequest(GroundPlanningWorkspaces pool, WholeGroundMap map, GroundPlanner planner,
    GroundQuestion question) : NavNativePathRequest(pool, question.Start)
{
    private protected override bool SharesStart(Vector3 start, Vector3 feet) => map.SharesStart(start, feet);

    private protected override (NavNativeHandle View, NavNativeQuery Query) Freeze(Vector3 start)
        => (map.View, map.Query(question));

    private protected override void Finished(NavPath path, in khaoz_nav_answer answer)
        => planner.Record(answer.straightened != 0 ? path : null);
}
