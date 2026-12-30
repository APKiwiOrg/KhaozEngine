using System;
using System.Numerics;

namespace KhaozEngine.Navigation;

public sealed partial class GridPathPlanner
{
    internal partial class GridSearchRequest
    {
        /// <summary>Fixed leases for one raw grid planner or the adapters approved by the pool owner. Requests wait when all leases are occupied.
        /// Nesting keeps slot and queue assignment private to the request and its pool.</summary>
        internal sealed class GridPlanningWorkspaces : LeasedPlanWorkspaces
        {
            RequestScratch[] _scratch;

            internal GridPlanningWorkspaces(GridPathPlanner planner, int count, PathQueryBudget largestBudget,
                int generation = 0)
                : base(count, largestBudget)
            {
                planner.RequireRegionRequestSupport();
                Planner = planner;

                // Each reconstructed node was popped, and each candidate box covers at most its layer.
                int chainCapacity = Math.Clamp(largestBudget.MaxExpandedNodes, 0, planner._totalNodes);
                int frontierCapacity = planner.WorkspaceFrontierCapacity(chainCapacity, largestBudget);
                _scratch = new RequestScratch[count];
                for (int slot = 0; slot < count; slot++)
                {
                    _scratch[slot] = new RequestScratch(planner._totalNodes, planner._space.Layers.Count, frontierCapacity, chainCapacity);
                    _scratch[slot].SeedGeneration(generation);
                }
            }

            internal GridPathPlanner Planner { get; }

            internal RequestScratch ScratchAt(int slot) => _scratch[slot];

            /// <summary>Requires the grid workspace implementation before either begin door checks ownership.</summary>
            internal static GridPlanningWorkspaces Require(PathPlanWorkspaces workspaces)
            {
                ArgumentNullException.ThrowIfNull(workspaces);
                if (workspaces is not GridPlanningWorkspaces pool)
                    throw new ArgumentException("The workspace pool belongs to another planner.", nameof(workspaces));
                return pool;
            }

            /// <summary>Checks that a raw planner can use the pool for the declared query.</summary>
            internal void ValidateRaw(GridPathPlanner planner, PathQueryBudget budget)
            {
                using var call = new PoolCall(this);
                ThrowIfDisposed();
                if (!ReferenceEquals(Planner, planner))
                    throw new ArgumentException("The workspace pool belongs to another planner.", "workspaces");
                ValidateBudget(budget);
            }

            /// <summary>Starts a search on this pool's planner.</summary>
            internal PathPlanRequest BeginRaw(Vector3 start, NavGoalRegion goal, float radius, PathQueryBudget budget)
            {
                using var call = new PoolCall(this);
                ThrowIfDisposed();
                return Attach(new GridSearchRequest(RequestAdmission.Admit(this, start, goal, radius, budget)));
            }

            internal void RunMeasuredCall(GridSearchRequest request, PathWorkBudget budget, PathWorkByKind work)
            {
                using var call = new PoolCall(this);
                if (request.State == PathPlanState.Pending) request.AdvanceMeasuredOwned(budget, work);
            }

            private protected override void ClearWorkspaces() => _scratch = Array.Empty<RequestScratch>();

            /// <summary>One validated query for this pool. A request can only read the admitted inputs.</summary>
            internal sealed class RequestAdmission
            {
                private RequestAdmission(GridPlanningWorkspaces pool, Vector3 start, NavGoalRegion goal, float radius,
                    PathQueryBudget budget)
                {
                    Pool = pool;
                    Start = start;
                    Goal = goal;
                    Radius = radius;
                    Budget = budget;
                }

                internal GridPlanningWorkspaces Pool { get; }
                internal Vector3 Start { get; }
                internal NavGoalRegion Goal { get; }
                internal float Radius { get; }
                internal PathQueryBudget Budget { get; }

                internal static RequestAdmission Admit(GridPlanningWorkspaces pool, Vector3 start, NavGoalRegion goal,
                    float radius, PathQueryBudget budget)
                {
                    pool.Planner.ValidateRegion(goal, radius);
                    pool.ValidateBudget(budget);
                    return new RequestAdmission(pool, start, goal, radius, budget);
                }
            }
        }
    }
}
