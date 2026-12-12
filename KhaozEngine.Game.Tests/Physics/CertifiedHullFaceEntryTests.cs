using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

public sealed class CertifiedHullFaceEntryTests
{
    [Theory]
    [InlineData(1524, true)]
    [InlineData(1525, false)]
    public void SharedSnapshotFaceEntryLimitRefusesTheEntireSweep(int entries, bool admitted)
    {
        const int sides = 254;
        var points = new Vector3[2 * sides];
        var faces = new int[sides + 2][];
        var bottom = new int[sides];
        var top = new int[sides];
        for (int side = 0; side < sides; side++)
        {
            float angle = side * (2 * MathF.PI / sides);
            points[side] = new(8 * MathF.Cos(angle), -1, 8 * MathF.Sin(angle));
            points[side + sides] = points[side] + Vector3.UnitY;
            bottom[side] = side;
            top[sides - 1 - side] = side + sides;
            int next = (side + 1) % sides;
            faces[side] = [next, side, side + sides, next + sides];
        }
        faces[sides] = bottom;
        // A malformed readback adds one in-range index while leaving the face and point counts intact.
        faces[sides + 1] = admitted ? top : [.. top, top[0]];
        Assert.Equal(entries, faces.Sum(face => face.Length));
        Assert.Equal(256, faces.Length);

        var box = new InstalledColliderLeaf(1, 0, 1, Pose.At(new(0, 2, 0)), new BoxShape(new(0.5f)),
            default, new(-1, 1, -1), new(1, 3, 1), 0, true);
        var hull = new InstalledColliderLeaf(2, 0, 1, Pose.Identity, new ConvexHullShape(points), default,
            new(-9, -2, -9), new(9, 1, 9), 0, true) { HullFaces = faces };

        Assert.True(PhysicsEvidenceSnapshot.TryCreate(1, [box], [box.Key], out var boxOnly));
        HitContains(Sweep(boxOnly), 0.25, 0.25);

        bool created = PhysicsEvidenceSnapshot.TryCreate(1, [box, hull], [box.Key, hull.Key], out var snapshot);
        Assert.Equal(admitted, created);
        if (admitted)
        {
            Assert.NotNull(snapshot);
            var captured = Assert.IsType<SnapshotHullShape>(snapshot.Leaves[1].Represented);
            int capturedEntries = 0;
            for (int face = 0; face < captured.FaceCount; face++) capturedEntries += captured.Face(face).Length;
            Assert.Equal(entries, capturedEntries);
            HitContains(Sweep(snapshot, verticalTravel: -1), 0.25, 0.25);
        }
        else
        {
            Assert.Null(snapshot);
            Refused(Sweep(snapshot));
        }
    }

    static CapsuleSweepResult Sweep(PhysicsEvidenceSnapshot? snapshot, float verticalTravel = -4) =>
        PhysicsProofQueries.SweepCapsuleCertified(new PhysicsProofInput(snapshot, new(1, QueryFilter.StaticsOnly)),
            new(0.25f, 0), Pose.At(new(0, 3, 0)), new(0, verticalTravel, 0), stackalloc int[2], new CapsuleSweepProofScratch());
}
