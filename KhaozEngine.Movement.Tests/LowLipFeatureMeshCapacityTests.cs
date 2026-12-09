using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using Xunit;
using static KhaozEngine.Tests.Movement.CornerFeatureControlScene;
using static KhaozEngine.Tests.Movement.CornerFeatureOracle;

namespace KhaozEngine.Tests.Movement;

public sealed class LowLipFeatureMeshCapacityTests
{
    [Theory]
    [InlineData(128, CapsuleFeatureStatus.Complete)]
    [InlineData(129, CapsuleFeatureStatus.CapacityExceeded)]
    public void LocalCandidateLimitSaturatesWithoutPublishingAPrefix(int count, CapsuleFeatureStatus expected)
    {
        var triangles = new Triangle[count];
        for (int i = 0; i < count; i++)
        {
            // Only the interior projection of the lower capsule endpoint lies in reach of each plane.
            float y = i / 1048576f;
            triangles[i] = new(new(-1, y, -1), new(1, y, -1), new(0, y, 1));
        }

        CheckMesh(triangles, new(0, 0.5f, 0), 0.001f, expected);
    }

    [Theory]
    [InlineData(256, CapsuleFeatureStatus.Complete)]
    [InlineData(257, CapsuleFeatureStatus.CapacityExceeded)]
    public void IncidentFaceLimitSaturatesWithoutPublishingAPrefix(int count, CapsuleFeatureStatus expected)
    {
        var ring = new Vector3[256];
        for (int i = 0; i < 64; i++)
        {
            float step = i / 32f;
            ring[i] = new(-1 + step, 0, -1);
            ring[64 + i] = new(1, 0, -1 + step);
            ring[128 + i] = new(1 - step, 0, 1);
            ring[192 + i] = new(-1, 0, 1 - step);
        }

        var triangles = new Triangle[count];
        for (int i = 0; i < ring.Length; i++)
            triangles[i] = new(Vector3.Zero, ring[i], ring[(i + 1) % ring.Length]);
        if (count > ring.Length)
        {
            Vector3 middle = (ring[0] + ring[1]) * 0.5f;
            triangles[0] = new(Vector3.Zero, ring[0], middle);
            triangles[^1] = new(Vector3.Zero, middle, ring[1]);
        }

        // A point inside a face, away from the high-valence vertex, avoids the separate local candidate limit.
        CheckMesh(triangles, new(0.25f, 0.5f, -0.75f), 0, expected);
    }

    static void CheckMesh(Triangle[] triangles, Vector3 centre, float band, CapsuleFeatureStatus expected)
    {
        // Shared proof input keeps the exact fixture independent of native mesh cooking.
        var leaf = new InstalledColliderLeaf(1, 0, 1, Pose.Identity, Mesh(triangles), default, new(-2), new(2), 0, true);
        Assert.True(PhysicsEvidenceSnapshot.TryCreate(1, [leaf], [leaf.Key], out var snapshot));
        var input = new PhysicsProofInput(snapshot, new(1, QueryFilter.StaticsOnly));
        var target = new StaticHandle(1);
        CapsuleIncidentFace[] faces = Sentinels(), original = (CapsuleIncidentFace[])faces.Clone();

        var evaluation = PhysicsProofQueries.QueryCapsuleFeature(input, target, new(0.25f, 0.5f),
            Pose.At(centre), band, faces.Length, stackalloc int[1]);
        evaluation.CopyTo(faces, out _, default);

        if (expected == CapsuleFeatureStatus.CapacityExceeded)
        {
            AssertRefused(evaluation.Result, faces, original, expected);
            return;
        }

        Assert.Equal(expected, evaluation.Result.Status);
        Assert.Equal(target, evaluation.Result.Target);
        Assert.Equal(CapsuleFeatureKind.FaceInterior, evaluation.Result.Kind);
        Assert.Equal(1, evaluation.Result.Written);
        Assert.NotEqual(original[0], faces[0]);
        Assert.Equal(Vector3.UnitY, faces[0].Normal);
        Assert.Equal(original[1..], faces[1..]);
    }
}
