using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    public static IEnumerable<object[]> YawCrateRows() =>
        [[FootprintPartition.Boxes], [FootprintPartition.Hulls], [FootprintPartition.Mesh]];

    [Theory, MemberData(nameof(YawCrateRows)), Trait("Category", "NativePhysics")]
    public void YawRotatedCrateEdgeKeepsVerticalWallsInCompleteQuery(FootprintPartition partition)
    {
        using var diagnostics = new SourceDiagnosticScope();
        using var scene = new SupportFootprintScene();
        Vector3 axis = InstallYawCrate(scene, partition);
        var request = Request(x: axis.X, z: axis.Z);
        using var lease = scene.AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
        CheckQueryOracle(scene, request, result, members, joins);
        Assert.Equal(SupportProposalStatus.Contact, result.FootVerdict.Status);
        Assert.Contains(members.Take(result.Members), m => !m.HasDiscMaximum);
        Assert.Contains(members.Take(result.Members), m => m.HasDiscMaximum && m.DiscHeightLower <= 0.25 && m.DiscHeightUpper >= 0.25);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProposalInteriorKeepsEveryDecidedFastEdge(bool boundary)
    {
        using var diagnostics = new SourceDiagnosticScope();
        var pose = new Pose(new(0, 0.125f, 0), Quaternion.CreateFromAxisAngle(
            boundary ? Vector3.UnitY : Vector3.UnitZ, 0.65f));
        var request = Request();
        var polygon = SourceTriangle(default, [new(-2, 0, -2), new(2, 0, 2), new(2, 0, -2)], pose);
        var axis = FeaturePoint.Exact(Vector3.Zero);
        var radius = FeatureNumber.Exact(request.Radius);
        FeatureNumber length = FeatureNumber.Enclosed(FeaturePoint.Dot(polygon.Normal, polygon.Normal).Bounds.Sqrt());
        FeatureNumber scale = radius.Divide(length);
        FeatureNumber x = axis.X.Subtract(polygon.Normal.X.Multiply(scale, exactZeroProducts: true));
        FeatureNumber z = axis.Z.Subtract(polygon.Normal.Z.Multiply(scale, exactZeroProducts: true));
        FeaturePoint first = polygon.Vertices[0];
        FeatureNumber y = first.Y.Add(polygon.Normal.X.Multiply(first.X.Subtract(x), exactZeroProducts: true)
            .Add(polygon.Normal.Z.Multiply(first.Z.Subtract(z), exactZeroProducts: true)).Divide(polygon.Normal.Y));
        var point = new FeaturePoint(x, y, z);
        for (int i = 0; i < polygon.Edges.Length; i++)
            Assert.Equal(boundary && i == 0 ? GeometrySign.Zero : GeometrySign.Positive, polygon.EdgeSide(point, i));
        Assert.Equal(boundary ? GeometrySign.Zero : GeometrySign.Positive,
            polygon.SourcePredicates.ProposalInterior(polygon, point, axis, radius));
        Assert.Equal(0, SupportQueryDiagnostics.Snapshot().ExactFallbacks);
    }

    internal static void AssertSourceFallbacks() => Assert.True(SupportQueryDiagnostics.Snapshot().ExactFallbacks > 0);

    internal sealed class SourceDiagnosticScope : IDisposable
    {
        internal SourceDiagnosticScope() { SupportQueryDiagnostics.Enable(true); SupportQueryDiagnostics.Reset(); }
        public void Dispose() => SupportQueryDiagnostics.Enable(false);
    }
}
