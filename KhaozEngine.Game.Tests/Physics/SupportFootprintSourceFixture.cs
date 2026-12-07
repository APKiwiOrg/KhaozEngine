using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Locomotion.Contacts;
using Xunit;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Physics;

internal static class SupportFootprintSourceFixture
{
    internal static InstalledPoseOperator Map(in Pose pose)
    {
        M columns = Represented(pose.Orientation);
        var basis = new RepresentedBasis(columns.X.AsSingle(), columns.Y.AsSingle(), columns.Z.AsSingle());
        Assert.True(InstalledPoseOperator.TryCreateRepresented(pose, basis, out var map));
        return map;
    }

    internal static Pose PrimitiveCentre(PhysicsShape shape, in Pose authored, M columns)
    {
        if (shape is not CylinderShape cylinder) return authored;
        var local = V.From(new Vector3(0, cylinder.Length * 0.5f, 0));
        return authored with { Position = RoundedPoint(columns, V.From(authored.Position), local).AsSingle() };
    }

    internal static StaticHandle InstallPolyhedron(SupportFootprintScene scene, PhysicsShape shape, in Pose pose)
    {
        var authored = SupportNeighborhoodOracle.FixtureFaces(default, shape, pose, Real(pose.Orientation));
        var owner = scene.Install(shape, pose);
        AssertInstalledFaces(scene, owner, authored);
        return owner;
    }

    internal static void AssertInstalledFaces(SupportFootprintScene scene, StaticHandle owner, IReadOnlyList<OracleFace> authored)
    {
        var expected = authored.Select(face => face.ExactVertices!).ToList();
        var actual = scene.CapturedFaces.Where(face => face.Face.Static == owner).ToArray();
        Assert.NotEmpty(expected);
        Assert.Equal(expected.Count, actual.Length);
        foreach (var face in actual)
        {
            int index = expected.FindIndex(loop => SameWinding(loop, face.Real) &&
                SameWinding(loop, face.Face.ExactVertices!));
            Assert.True(index >= 0, $"Installed face {owner.Value}/{face.Face.ElementId} lacks its authored loop.");
            expected.RemoveAt(index);
        }
    }

    static bool SameWinding(V[] source, V[] represented)
    {
        if (source.Length != represented.Length) return false;
        int start = AuthoredGeometryMatch.Nearest(represented[0], source);
        return start >= 0 && Enumerable.Range(1, represented.Length - 1).All(i =>
            AuthoredGeometryMatch.Nearest(represented[i], source) == (start + i) % source.Length);
    }
}
