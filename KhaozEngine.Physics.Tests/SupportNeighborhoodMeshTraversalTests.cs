using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public sealed class SupportNeighborhoodMeshTraversalTests
{
    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void TraversalBudgetExhaustionDiscardsTheRetainedCount(int remaining, bool expectedComplete)
    {
        var mesh = new SnapshotMeshShape(
            [new(-1, 0, -1), new(1, 0, -1), new(-1, 0, 1), new(1, 0, -1), new(1, 0, 1), new(-1, 0, 1)],
            [0, 1, 2, 3, 4, 5]);
        var index = RepresentedMeshBoundsIndex.For(mesh);
        Assert.True(InstalledPoseOperator.TryCreateRepresented(Pose.Identity,
            new(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ), out var placement));
        Span<int> candidates = stackalloc int[2];
        ReadOnlySpan<double> point = [0, 0.125, 0];

        bool complete = index.TryCollectNeighborhood(placement, point, point, 0.25, candidates, ref remaining, out int count);

        Assert.Equal(expectedComplete, complete);
        Assert.Equal(expectedComplete ? 2 : 0, count);
        if (complete) Assert.Equal([0, 1], candidates[..count].ToArray());
    }
}
