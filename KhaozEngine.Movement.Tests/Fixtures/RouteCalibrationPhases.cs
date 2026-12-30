using System;
using KhaozEngine.Navigation;
using Phase = KhaozEngine.Navigation.GridPathPlanner.SearchPhase;

namespace KhaozEngine.Tests.Movement;

/// <summary>Positions production cursors at the operations sampled by the phase rows.</summary>
internal static class RouteCalibrationPhases
{
    internal static readonly ReconstructionSlice[] Reconstruction =
    [
        new(Phase.Parent, Phase.Reverse, 108567, 2049),
        new(Phase.Reverse, Phase.Decode, 110616, 1024),
        new(Phase.Decode, Phase.Allocate, 111640, 4096),
        new(Phase.Copy, Phase.Done, 115738, 2048),
    ];

    internal readonly record struct ReconstructionSlice(Phase Phase, Phase Next, int PrefixUnits, int Units)
    {
        internal PathWorkBudget Budget => new(Units);

        internal void Prepare(GridPathPlanner.GridSearchRequest request)
        {
            request.Advance(new(PrefixUnits));
            if (request.State != PathPlanState.Pending || request.NextPhaseForTests != Phase ||
                request.WorkSpent != PrefixUnits)
                throw new InvalidOperationException($"The reconstruction cursor did not reach the start of {Phase}.");
        }
    }
}
