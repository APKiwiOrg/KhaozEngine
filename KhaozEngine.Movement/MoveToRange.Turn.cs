using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

public sealed partial class MoveToRange
{
    /// <summary>The row of this mover in a pool whose movers take turns. The host sets it before the tick.</summary>
    internal PlanningRank PlanningRank
    {
        get => _follower.Turn?.Rank ?? PlanningRank.Near;
        set
        {
            if (_follower.Turn is { } turn) turn.Rank = value;
        }
    }

    /// <summary>What keeps this mover from its route.</summary>
    internal PlanningWait PlanningWait => _follower.Waits;
}
