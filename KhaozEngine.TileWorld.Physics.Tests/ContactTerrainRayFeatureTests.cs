using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Tests.Physics;
using KhaozEngine.Tests.TileWorld.Physics.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Physics;

public sealed class ContactTerrainRayFeatureTests
{
    public static IEnumerable<object[]> Cases() => PhysicsBackendWorlds.WithBackends([[false], [true]]);

    [Theory]
    [Trait("Issue", "2106")]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(Cases))]
    public void CaptureRequiresTheSelectedTriangleOrAnUnambiguousLeaf(bool upperCanBeBound, bool candidate)
    {
        // Both heights give the same binary32 ray distance from Y = 4 with range 8.
        const float upperY = 1f / (1 << 25), drift = 1f / (1 << 12);
        int upper = candidate && !upperCanBeBound ? 1 : 0;
        float lowerOffset = !candidate && upperCanBeBound ? 9f / 16 : 0;
        MovementSurfaceFeature[] authored = new MovementSurfaceFeature[2];
        authored[upper] = Triangle(upper, upperY, 0);
        authored[1 - upper] = Triangle(1 - upper, 0, lowerOffset);
        var displacement = candidate ? Vector3.Zero : new Vector3(drift, 0, 0);
        Vector3[] represented =
        [
            .. ContactTerrainDistortedScene.Represented(authored[0], displacement),
            .. ContactTerrainDistortedScene.Represented(authored[1], displacement),
        ];
        using var scene = new ContactTerrainDistortedScene(authored, represented, drift, joined: false,
            authoritative: true, describe: (_, _) => authored[upper],
            backend: candidate ? PhysicsBackend.Jolt : PhysicsBackend.Bepu);
        var options = new PhysicsNavBakeOptions(-0.125f, -0.125f, 0.125f, 0.125f, 0.25f, 4, 8, 0.75f, 1, 8);

        if (!upperCanBeBound)
        {
            var refusal = Assert.Throws<PhysicsNavDescentEvidenceException>(() => Capture());
            Assert.Equal(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous, refusal.Reason);
            Assert.Equal(0, refusal.ColumnX);
            Assert.Equal(0, refusal.ColumnZ);
            return;
        }

        var evidence = Capture();
        Assert.Equal(2, evidence.FaceCount);
        var raw = Assert.Single(evidence.RawBindings.ToArray());
        Assert.Equal(authored[upper].Key, evidence.Face(raw.Face).Key);

        PhysicsNavDescentEvidence Capture()
        {
            if (!candidate) return scene.Capture(options);
            using var bake = scene.CapturePublic(options);
            return Assert.IsType<PhysicsNavDescentEvidence>(bake.DescentEvidence);
        }

        static MovementSurfaceFeature Triangle(int part, float y, float x) =>
            ContactTerrainDistortedScene.Feature(part, new(x - 1, y, -1), new(x, y, 1), new(x + 1, y, -1));
    }
}
