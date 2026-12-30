using System;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

public sealed partial class GroundNavigation
{
    /// <summary>
    /// Whether this profile supports fixed-quota region planning. Profiles with missing layer surface heights
    /// require synchronous planning.
    /// </summary>
    public bool SupportsPlanningRequests
    {
        get
        {
            foreach (NavGrid grid in Space.Layers)
                if (!grid.HasSurfaceHeights) return false;
            return true;
        }
    }

    /// <summary>
    /// Creates a caller-owned workspace pool for this profile and every mover of it, including the movers that
    /// straighten their routes.
    /// </summary>
    /// <param name="count">The number of workspaces. Use one per sharing follower or mover to avoid waiting.</param>
    /// <param name="largestBudget">
    /// The largest expansion and snap limits of any query using this pool. Null uses
    /// <see cref="PathQueryBudget.Default"/>.
    /// </param>
    /// <returns>
    /// A pool to pass in <see cref="PathPlanningConfig"/>. Keep it alive while its owners use it, serialize
    /// their access, and reset them before disposing the pool.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="count"/> is below one or the snap radius in <paramref name="largestBudget"/> is NaN.
    /// </exception>
    /// <exception cref="NotSupportedException"><see cref="SupportsPlanningRequests"/> is false.</exception>
    public PathPlanWorkspaces CreatePlanningWorkspaces(int count, PathQueryBudget? largestBudget = null)
    {
        if (!SupportsPlanningRequests)
            throw new NotSupportedException("This ground navigation profile requires synchronous planning.");
        return new GroundPlanningWorkspaces(this, count, largestBudget ?? PathQueryBudget.Default);
    }
}
