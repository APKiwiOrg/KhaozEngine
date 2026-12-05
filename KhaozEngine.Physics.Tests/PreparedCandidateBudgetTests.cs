using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed class PreparedCandidateBudgetTests
{
    private const int Generation = 7, Sentinel = -1;
    private static readonly BoxShape Shape = new(new(0.25f));
    private static readonly PhysicsAabb PointAperture = new(Vector3.Zero, Vector3.Zero);

    [Theory]
    [InlineData(2, PhysicsEvidenceStatus.Complete)]
    [InlineData(3, PhysicsEvidenceStatus.Unresolved)]
    public void OnlyIntersectingSelectedLeavesConsumeThePreparedBudget(int nearby, PhysicsEvidenceStatus expected)
    {
        const int budget = 2;
        var installed = Enumerable.Range(0, nearby + 2).Select(i => Leaf(i + 1, i < nearby ? 0 : 10)).ToArray();
        var index = Prepare(installed);
        int[] output = [Sentinel, Sentinel];
        var selection = new PhysicsSelection(Generation, MaximumWork: budget);
        var bounds = new PhysicsAabb(new(0.5f), new(0.5f));

        Assert.Equal(expected, index.Collect(bounds, selection, output, out int required));
        Assert.Equal(expected == PhysicsEvidenceStatus.Complete ? budget : 0, required);
        Assert.Equal(expected == PhysicsEvidenceStatus.Complete ? [0, 1] : [Sentinel, Sentinel], output);
    }

    [Fact]
    public void UnboundedStaticTargetStillRequiresABoundedInventoryScan()
    {
        var installed = Enumerable.Range(1, PhysicsCandidateIndex.MaximumWork + 1).Select(id => Leaf(id)).ToArray();
        var index = Prepare(installed);
        var selection = new PhysicsSelection(Generation) { StaticTarget = installed[0].LogicalBodyId };
        int[] output = [Sentinel];

        Assert.Equal(PhysicsEvidenceStatus.Unresolved,
            index.Collect(PhysicsAabb.AllFinite, selection, output, out int required));
        Assert.Equal(0, required);
        Assert.Equal(Sentinel, output[0]);
    }

    [Theory]
    [InlineData(4096, PhysicsEvidenceStatus.Complete)]
    [InlineData(4097, PhysicsEvidenceStatus.Unresolved)]
    public void IntersectingExcludedLeavesConsumeTheTraversalBudget(int count, PhysicsEvidenceStatus expected)
    {
        var installed = Enumerable.Range(1, count).Select(id => Leaf(id) with { Dynamic = id == count }).ToArray();
        var index = Prepare(installed);
        var excluded = Enumerable.Range(2, count - 2).Reverse().ToArray();
        var selection = new PhysicsSelection(Generation, ExcludedStaticBodyIds: excluded, MaximumWork: 2);
        int[] output = [Sentinel, Sentinel];

        Assert.Equal(expected, index.Collect(PointAperture, selection, output, out int required));
        Assert.Equal(expected == PhysicsEvidenceStatus.Complete ? 2 : 0, required);
        Assert.Equal(expected == PhysicsEvidenceStatus.Complete ? [0, count - 1] : [Sentinel, Sentinel], output);
    }

    [Theory]
    [InlineData(4096, PhysicsEvidenceStatus.Complete)]
    [InlineData(4097, PhysicsEvidenceStatus.Unresolved)]
    public void UncertifiedSelectionExaminationsHaveTheirOwnBudget(int unproved, PhysicsEvidenceStatus expected)
    {
        var installed = Enumerable.Range(1, unproved + 1).Select(id =>
            id == 1 ? Leaf(id) : Leaf(id, 10) with { Certified = false }).ToArray();
        var index = Prepare(installed);
        var selection = new PhysicsSelection(Generation, ExcludedStaticBodyIds: Enumerable.Range(2, unproved).ToArray());
        int[] output = [Sentinel];

        Assert.Equal(expected, index.Collect(PointAperture, selection, output, out int required));
        Assert.Equal(expected == PhysicsEvidenceStatus.Complete ? 1 : 0, required);
        Assert.Equal(expected == PhysicsEvidenceStatus.Complete ? 0 : Sentinel, output[0]);
    }

    private static InstalledColliderLeaf Leaf(int id, float x = 0)
    {
        var centre = new Vector3(x, 0, 0);
        return new(id, 0, 0, Pose.At(centre), Shape, default, centre - new Vector3(0.5f), centre + new Vector3(0.5f), 0, true);
    }

    private static PhysicsCandidateIndex Prepare(InstalledColliderLeaf[] installed)
    {
        var keys = installed.Select(leaf => leaf.Key).ToArray();
        Assert.True(PhysicsEvidenceSnapshot.TryCreate(Generation, installed, keys, out var snapshot));
        var index = snapshot!.Index;
        index.Prepare();
        return index;
    }
}
