using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed class PreparedCandidateBudgetTests
{
    [Theory]
    [InlineData(2, PhysicsEvidenceStatus.Complete)]
    [InlineData(3, PhysicsEvidenceStatus.Unresolved)]
    public void OnlyIntersectingSelectedLeavesConsumeThePreparedBudget(int nearby, PhysicsEvidenceStatus expected)
    {
        const int budget = 2, generation = 7, sentinel = -1;
        var shape = new BoxShape(new(0.25f));
        var installed = Enumerable.Range(0, nearby + 2).Select(i =>
        {
            var centre = new Vector3(i < nearby ? 0 : 10, 0, 0);
            return new InstalledColliderLeaf(i + 1, 0, 0, Pose.At(centre), shape, default,
                centre - new Vector3(0.5f), centre + new Vector3(0.5f), 0, true);
        }).ToArray();
        var keys = installed.Select(leaf => leaf.Key).ToArray();
        Assert.True(PhysicsEvidenceSnapshot.TryCreate(generation, installed, keys, out var snapshot));
        snapshot!.Index.Prepare();
        var output = new[] { sentinel, sentinel };
        var selection = new PhysicsSelection(generation, MaximumWork: budget);
        var bounds = new PhysicsAabb(new(0.5f), new(0.5f));

        Assert.Equal(expected, snapshot.Index.Collect(bounds, selection, output, out int required));
        Assert.Equal(expected == PhysicsEvidenceStatus.Complete ? budget : 0, required);
        Assert.Equal(expected == PhysicsEvidenceStatus.Complete ? [0, 1] : new[] { sentinel, sentinel }, output);
    }
}
