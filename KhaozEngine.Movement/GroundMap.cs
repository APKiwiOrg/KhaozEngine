using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>What a question does with a block of a path world that exists and is not loaded.</summary>
internal enum MissingBlocks : byte
{
    /// <summary>The question ends there.</summary>
    Stop,

    /// <summary>The question asks for the block and waits until it is there.</summary>
    Wait,

    /// <summary>The block counts as ground where nobody stands.</summary>
    Close,
}

/// <summary>A path question of a profile. Without a region the goal is a point.</summary>
internal readonly record struct GroundQuestion(Vector3 Start, Vector3 Point, NavGoalRegion? Region,
    PathQueryBudget Budget, bool Straighten);

/// <summary>The map that a ground profile asks: a whole bake, or a path world whose blocks come and go.</summary>
internal abstract class GroundMap
{
    /// <summary>What the body that follows a route asks.</summary>
    internal abstract NavRouteMap Routes { get; }

    /// <summary>Whether routes can be planned over several calls.</summary>
    internal abstract bool SupportsRequests { get; }

    /// <summary>Whether a route can wait for a part of the map.</summary>
    internal virtual bool CanWait => false;

    /// <summary>Makes what the first question needs.</summary>
    internal abstract void Prepare();

    internal abstract bool AllowsSegment(Vector3 from, Vector3 to);

    /// <summary>The stand to which a body near an edge first goes back. Null where it may stand, and where no such stand
    /// is known.</summary>
    internal abstract Vector3? WayBack(Vector3 feet);

    /// <summary>Whether a step leads a body back from an edge.</summary>
    internal abstract bool AllowsStepBack(Vector3 from, Vector3 to);

    /// <summary>Whether a route from the first point also begins at the second one.</summary>
    internal abstract bool SharesStart(Vector3 first, Vector3 second);

    /// <summary>Runs one question to its end.</summary>
    internal abstract NavNativeRoute FindPath(in GroundQuestion question, MissingBlocks missing);

    /// <summary>Whether a segment needs a part of the map that is not loaded, which this then asks for.</summary>
    internal virtual bool WaitsFor(Vector3 from, Vector3 to) => false;

    /// <summary>A question that can wait for a part of the map, for a mover without a pool.</summary>
    internal virtual PathPlanRequest Request(GroundPlanner planner, in GroundQuestion question)
        => throw new System.NotSupportedException("A whole map answers at once.");

    /// <summary>The same question, spread over the calls of its owner.</summary>
    internal abstract LeasedPathRequest Request(GroundPlanningWorkspaces pool, GroundPlanner planner,
        in GroundQuestion question);

    /// <summary>The same map for a view of the profile that leaves out more areas.</summary>
    internal abstract GroundMap For(GroundNavigation view);

    /// <summary>Adds the places of the square and of the point's own cell by row, column and height.</summary>
    internal abstract GroundMapCoverage FindStands(Vector3 centre, float halfExtent, List<Vector3> feet);
}
