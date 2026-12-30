using System;
using System.Numerics;
using RequestAdmission = KhaozEngine.Navigation.GridPathPlanner.GridSearchRequest.GridPlanningWorkspaces.RequestAdmission;

namespace KhaozEngine.Navigation;

public sealed partial class GridPathPlanner
{
    /// <summary>Frozen raw region query. Only an advance by an owner holding a lease starts or resumes the stepper.</summary>
    internal sealed partial class GridSearchRequest : LeasedPathRequest
    {
        readonly RequestAdmission _admission;
        RequestStepper _stepper;
        bool _started;

        GridSearchRequest(RequestAdmission admission)
            : base((admission ?? throw new ArgumentNullException(nameof(admission))).Pool)
            => _admission = admission;

        GridPlanningWorkspaces Pool => _admission.Pool;

        /// <summary>Reports whether the stepper holds the staged result array before publication.</summary>
        internal bool HasStagedResultArrayForTests => _stepper.HasStagedResultArrayForTests;

        /// <summary>Predicts the next paid operation while this request holds a lease.
        /// Done means no work is due, including a pending request that will publish with zero work.</summary>
        internal SearchPhase NextPhaseForTests
        {
            get
            {
                if (State != PathPlanState.Pending || !HasLease) return SearchPhase.Done;
                if (_started) return _stepper.Phase;

                GridPathPlanner planner = Pool.Planner;
                if (planner._space.Layers.Count > 1) return SearchPhase.Layer;
                return planner._traversal is null && SnapRingLimit(planner._space.Layers[0], _admission.Budget.SnapRadius) < 0
                    ? SearchPhase.Done : SearchPhase.Snap;
            }
        }

        /// <summary>The query feet of the search.</summary>
        Vector3 Start => _admission.Start;

        // Valid only while the request holds its lease.
        RequestScratch Scratch => Pool.ScratchAt(Slot);

        public override bool StartsFrom(Vector3 feet)
        {
            if (SameBits(Start.X, feet.X) && SameBits(Start.Y, feet.Y) && SameBits(Start.Z, feet.Z)) return true;
            var planner = Pool.Planner;
            return Resolve(planner, Start) is { } original && Resolve(planner, feet) == original;
        }

        (int Layer, int X, int Z)? Resolve(GridPathPlanner planner, Vector3 feet)
        {
            int layer = planner._space.LayerAt(feet);
            NavGrid grid = planner._space.Layers[layer];
            Vector2? snap = planner.SnapToPassable(layer, grid, new Vector2(feet.X, feet.Z), _admission.Radius,
                _admission.Budget.SnapRadius, out _);
            if (snap is not Vector2 position) return null;
            (int x, int z) = grid.CellOf(position.X, position.Y);
            return (layer, x, z);
        }

        static bool SameBits(float first, float second)
            => BitConverter.SingleToInt32Bits(first) == BitConverter.SingleToInt32Bits(second);

        private protected override NavPath? RunSlice(int quota, ref int spent)
        {
            if (!_started)
            {
                _stepper = new RequestStepper(Pool.Planner, Scratch, Start, _admission.Goal, _admission.Radius, _admission.Budget);
                _started = true;
            }

            _stepper.RunSlice(quota, ref spent);
            return _stepper.Result;
        }

        /// <summary>Runs one guarded advance and accumulates its completed operations in caller-owned test counters.</summary>
        internal void AdvanceForTests(PathWorkBudget budget, PathWorkByKind work)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(budget.Units, 1);
            ArgumentNullException.ThrowIfNull(work);
            Pool.RunMeasuredCall(this, budget, work);
        }

        // Keep the measured dispatch off the ordinary lease, publication and cancellation path.
        void AdvanceMeasuredOwned(PathWorkBudget budget, PathWorkByKind work)
        {
            if (!HasLease) return;
            try
            {
                int spent = 0;
                NavPath? path;
                try
                {
                    path = RunMeasuredSlice(budget.Units, ref spent, work);
                }
                finally
                {
                    if (spent > 0) Spend(spent);
                }

                if (path is not null) Complete(path);
            }
            catch
            {
                CancelPending();
                throw;
            }
        }

        NavPath? RunMeasuredSlice(int quota, ref int spent, PathWorkByKind work)
        {
            if (!_started)
            {
                _stepper = new RequestStepper(Pool.Planner, Scratch, Start, _admission.Goal, _admission.Radius, _admission.Budget);
                _started = true;
            }

            _stepper.RunMeasuredSlice(quota, ref spent, work);
            return _stepper.Result;
        }

        private protected override void ClearLease() => _stepper = default;
    }
}
