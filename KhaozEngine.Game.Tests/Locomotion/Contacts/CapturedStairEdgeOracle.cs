using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Tests.Physics;
using Xunit;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Locomotion.Contacts;

/// <summary>Exact edge/disc discriminants from installed source operands under both actual transform readings.</summary>
internal sealed partial class CapturedStairEdgeOracle
{
    readonly List<(StaticHandle Owner, V[] Real, V[] Represented, SupportPolygon? Raw)> faces = [];

    internal CapturedStairEdgeOracle(CapturedStairSweepFixture fixture)
    {
        using var lease = fixture.Read();
        if (fixture.Scene.CapturedFaces.Count != 0)
        {
            foreach (var face in fixture.Scene.CapturedFaces.Where(f => f.Face.Normal.Y > 0))
                faces.Add((face.Face.Static, face.Real, face.Face.ExactVertices!, null));
        }
        else CaptureBepu(fixture);

        AssertAuthoredTops(fixture, lease.Origin);
        lease.AssertCurrent();
    }

    void AssertAuthoredTops(CapturedStairSweepFixture fixture, Vector3 origin)
    {
        var authored = fixture.AuthoredTops.Select(top =>
        {
            M rotation = Real(top.Pose.Orientation);
            V position = V.From(top.Pose.Position) - V.From(origin);
            V[] corners = Array.ConvertAll(top.Corners, point => rotation.Apply(V.From(point)) + position);
            return (top.Owner, Corners: corners);
        }).ToList();
        Assert.Equal(authored.Count, faces.Count);
        foreach (var face in faces)
        {
            int index = authored.FindIndex(top => top.Owner == face.Owner &&
                Matches(top.Corners, face.Real) && Matches(top.Corners, face.Represented));
            Assert.True(index >= 0, $"Installed upward face on static {face.Owner.Value} differs from the authored stair.");
            authored.RemoveAt(index);
        }

        static bool Matches(V[] authored, V[] installed)
        {
            if (authored.Length != installed.Length) return false;
            int start = AuthoredGeometryMatch.Nearest(installed[0], authored);
            if (start < 0) return false;
            return Enumerable.Range(1, installed.Length - 1).All(i =>
                AuthoredGeometryMatch.Nearest(installed[i], authored) == (start + i) % authored.Length);
        }
    }

    internal void AssertSeparated(IEnumerable<SupportFootprintRequest> requests)
    {
        Assert.NotEmpty(requests);
        foreach (var request in requests)
            foreach (var face in faces)
                for (int edge = 0; edge < face.Real.Length; edge++)
                {
                    R real = Residual(face.Real, edge, request), represented = Residual(face.Represented, edge, request);
                    // Squared-distance separation exceeds 1e-7 m2 in both readings, well outside the 1e-9 conflict.
                    Assert.True(Abs(real) > new R(1, 10_000_000), $"Real edge/disc residual {real} at {request.Axis}.");
                    Assert.True(Abs(represented) > new R(1, 10_000_000), $"Represented edge/disc residual {represented} at {request.Axis}.");
                    Assert.Equal(real > R.Zero, represented > R.Zero);
                }
    }

    internal bool HasMapDisagreement(SupportFootprintRequest request) => faces.Any(face =>
        Enumerable.Range(0, face.Real.Length).Any(edge =>
            Residual(face.Real, edge, request) < R.Zero && Residual(face.Represented, edge, request) > R.Zero));

    internal void AssertRepresentedDisagreement(SupportFootprintRequest request)
    {
        Quaternion literal = new(0, 0.70710677f, 0, 0.70710677f);
        Assert.Equal(new[] { 0x33800000, 0, unchecked((int)0xbf7fffff), 0, 0x3f800000, 0,
            0x3f7fffff, 0, 0x33800000 }, InstalledSupportPoseTests.CoefficientBits(literal));
        var disagreement = faces.SelectMany(face => Enumerable.Range(0, face.Real.Length)
            .Select(edge => (face, edge))).First(pair => Residual(pair.face.Real, pair.edge, request) < R.Zero &&
                Residual(pair.face.Represented, pair.edge, request) > R.Zero);
        Assert.True(Residual(disagreement.face.Real, disagreement.edge, request) < R.Zero);
        Assert.True(Residual(disagreement.face.Represented, disagreement.edge, request) > R.Zero);
        if (disagreement.face.Raw is { } polygon)
            Assert.Equal(GeometrySign.Positive, polygon.SourcePredicates.EdgeDiscriminant(
                polygon, disagreement.edge, FeaturePoint.Exact(new Vector3(request.Axis.X, 0, request.Axis.Y)),
                FeatureNumber.Exact(request.Radius)));
    }

    internal bool IsNearTangency(SupportFootprintRequest request) => faces.Any(face =>
        Enumerable.Range(0, face.Real.Length).Any(edge =>
            Abs(Residual(face.Real, edge, request)) < new R(1, 10_000_000) &&
            Abs(Residual(face.Represented, edge, request)) < new R(1, 10_000_000)));

    internal void AssertNearTangency(SupportFootprintRequest request) => Assert.True(IsNearTangency(request));

    static R Residual(V[] vertices, int edge, SupportFootprintRequest request)
    {
        V a = vertices[edge], b = vertices[(edge + 1) % vertices.Length];
        R x = b.X - a.X, z = b.Z - a.Z;
        R cross = (a.X - R.From(request.Axis.X)) * z - (a.Z - R.From(request.Axis.Y)) * x;
        R lengthSquared = x.Square() + z.Square();
        Assert.True(lengthSquared > R.Zero);
        // D / dot(E,E), with no rounded coordinates or production support predicates.
        return R.From(request.Radius).Square() - cross.Square() / lengthSquared;
    }
}
