using System.Linq;
using KhaozEngine.Navigation;
using Xunit;
using Phase = KhaozEngine.Navigation.GridPathPlanner.SearchPhase;

namespace KhaozEngine.Tests.Movement;

public sealed class RouteCalibrationPhaseWorkTests
{
    [Theory]
    [InlineData((int)Phase.Parent, (int)Phase.Reverse, (int)PathWorkKind.Parent, 2049, 2049)]
    [InlineData((int)Phase.Reverse, (int)Phase.Decode, (int)PathWorkKind.Reverse, 1024, 1024)]
    [InlineData((int)Phase.Decode, (int)Phase.Allocate, (int)PathWorkKind.Decode, 4096, 2048)]
    [InlineData((int)Phase.Copy, (int)Phase.Done, (int)PathWorkKind.Copy, 2048, 2048)]
    public void ReconstructionWindowSpendsOnlyItsNamedPhase(int phase, int next, int kind, int units, int operations)
    {
        var fixture = RouteCalibrationFixture.LongReconstruction();
        var slice = RouteCalibrationPhases.Reconstruction.Single(slice => slice.Phase == (Phase)phase);
        using var pool = fixture.CreatePool();
        using var request = fixture.BeginGrid(pool);
        slice.Prepare(request);

        var work = new PathWorkByKind();
        long prior = request.WorkSpent;
        request.AdvanceForTests(slice.Budget, work);

        Assert.Equal((Phase)next, request.NextPhaseForTests);
        Assert.Equal(units, request.WorkSpent - prior);
        Assert.Equal(units, work[(PathWorkKind)kind]);
        Assert.Equal(units, work.Total);
        Assert.Equal(operations, CalibrationWork.Operations(work, (PathWorkKind)kind));
    }
}
