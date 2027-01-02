namespace KhaozEngine.Movement;

public sealed partial class MoveToRange
{
    internal IStraighteningPlanner? Straightener => _straightener;

    private bool IsStraightened
        => _straightener?.LastStraightened is { } straightened && ReferenceEquals(straightened, _follower.ActivePath);

    // A step the guard refuses on a straightened segment replans once on the raw cell route, whose centre to centre
    // edges the bake proved, and the plan after it straightens again. A refused step on a raw route holds as before.
    private void FallBackToRawRoute<TPlanning>() where TPlanning : struct
    {
        if (!IsStraightened) return;
        _straightener!.FallBackOnce();
        _follower.PlanAnew<TPlanning>();
    }
}
