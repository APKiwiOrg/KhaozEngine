using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Scene;

public sealed class MapPolicyAcquisitionOwnershipTests
{
    [Fact]
    public void PrismClosure_RetiresEachReplacedSceneAndKeepsRealOverlapCharged()
    {
        using var fixture = NativeSceneFixtures.PolicyChain();
        var source = NativeSceneFixtures.Open(fixture, false);
        var admission = new MapSceneAdmission(new(MaxPreparedBytes: 2_000_000));
        var diagnostics = admission.ObserveAcquisition();
        using var active = admission.Enter();
        var first = MapSceneAcquisition.Run(source, MapSceneScopeTests.Window(0, 1), admission).Scene!;
        long before = admission.RetainedBytes;
        var complete = MapRoofPolicyAcquisition.Complete(first);
        Assert.Equal(3, complete.SurfaceView.Witness.Present.Count);
        Assert.Equal(3, diagnostics.Callers[MapAcquisitionCaller.PolicyReacquisition].Scenes);
        long expected = new MapAcquisitionInventoryOracle().Scene(complete);
        Assert.Equal(expected, admission.RetainedBytes);
        Assert.Equal(0, first.PreparationOwnership!.Bytes);
        Assert.True(diagnostics.Stages[MapAcquisitionStage.Policy].RetainedHighWater >= before + expected);
        Assert.Equal(0, admission.WorkspaceBytes);
        complete.PreparationOwnership!.Dispose();
        Assert.Equal(0, admission.RetainedBytes);
    }

    [Fact]
    public void RefusedPolicyReplacement_LeavesItsInputUsableAndCharged()
    {
        using var fixture = NativeSceneFixtures.PolicyChain();
        var source = NativeSceneFixtures.Open(fixture, false);
        var admission = new MapSceneAdmission(new(MaxPreparedBytes: 2_000_000));
        using var active = admission.Enter();
        var first = MapSceneAcquisition.Run(source, MapSceneScopeTests.Window(0, 1), admission).Scene!;
        long before = admission.RetainedBytes;
        using (admission.LimitPreparation(0, "MaxPlanBytes"))
        {
            var error = Assert.Throws<MapSceneSourceException>(() => MapRoofPolicyAcquisition.Complete(first));
            Assert.Equal(new MapSceneCapacity("MaxPlanBytes", 140, 0), error.Capacity);
        }
        Assert.True(first.Witness.CompleteForScope);
        Assert.Equal(before, first.PreparationOwnership!.Bytes);
        Assert.Equal(before, admission.RetainedBytes);
        first.PreparationOwnership.Dispose();
        Assert.Equal(0, admission.RetainedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LaterPolicyRefusal_ReleasesIntermediatesAndPreservesTheInput(bool enclosingCollector)
    {
        using var fixture = NativeSceneFixtures.PolicyChain();
        var source = NativeSceneFixtures.Open(fixture, false);
        var admission = new MapSceneAdmission(new(MaxPreparedBytes: 2_000_000));
        var diagnostics = admission.ObserveAcquisition();
        using var active = admission.Enter();
        using var collector = enclosingCollector ? admission.BeginPreparation() : null;
        var first = MapSceneAcquisition.Run(source, MapSceneScopeTests.Window(0, 1), admission).Scene!;
        long before = new MapAcquisitionInventoryOracle().Scene(first);
        int expansions = 0;
        MapSceneAdmission.PreparationWindow? laterWindow = null;
        diagnostics.Boundary = boundary =>
        {
            if (boundary.Stage == MapAcquisitionStage.Policy && boundary.Entering && ++expansions == 2)
                laterWindow = admission.LimitPreparation(0, "MaxPlanBytes");
        };
        try
        {
            var error = Assert.Throws<MapSceneSourceException>(() => MapRoofPolicyAcquisition.Complete(first));
            Assert.Equal(new MapSceneCapacity("MaxPlanBytes", 140, 0), error.Capacity);
        }
        finally
        {
            laterWindow?.Dispose();
            diagnostics.Boundary = null;
        }
        Assert.Equal(2, expansions);
        Assert.True(first.Witness.CompleteForScope);
        Assert.Single(first.SurfaceView.Witness.Present);
        Assert.Equal(before, first.PreparationOwnership!.Bytes);
        Assert.Equal(before, admission.RetainedBytes);
        Assert.Equal(0, admission.WorkspaceBytes);
        first.PreparationOwnership.Dispose();
        Assert.Equal(0, admission.RetainedBytes);
    }
}
