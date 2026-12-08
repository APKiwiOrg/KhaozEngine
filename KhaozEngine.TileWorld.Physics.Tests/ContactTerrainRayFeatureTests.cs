using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Tests.Physics;
using KhaozEngine.Tests.TileWorld.Physics.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Physics;

public sealed class ContactTerrainRayFeatureTests
{
    [Theory]
    [Trait("Issue", "2106")]
    [Trait("Category", "PhysicsParity")]
    [InlineData(false)]
    [InlineData(true)]
    public void CaptureRequiresTheSelectedTriangleOrAnUnambiguousLeaf(bool upperCanBeBound)
    {
        // Both heights give the same binary32 ray distance from Y = 4 with range 8.
        const float upperY = 1f / (1 << 25), drift = 1f / (1 << 12);
        int upper = upperCanBeBound ? 0 : 1;
        MovementSurfaceFeature[] authored = new MovementSurfaceFeature[2];
        authored[upper] = Triangle(upper, upperY, 0);
        authored[1 - upper] = Triangle(1 - upper, 0, 0);
        Vector3[] represented =
        [
            .. ContactTerrainDistortedScene.Represented(authored[0], Vector3.Zero),
            .. ContactTerrainDistortedScene.Represented(authored[1], Vector3.Zero),
        ];
        using var scene = new ContactTerrainDistortedScene(authored, represented, drift, joined: false,
            authoritative: true, describe: (_, _) => authored[upper],
            world: PhysicsBackendWorlds.CreateDefault(Vector3.Zero));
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
            using var bake = scene.CapturePublic(options);
            return Assert.IsType<PhysicsNavDescentEvidence>(bake.DescentEvidence);
        }

        static MovementSurfaceFeature Triangle(int part, float y, float x) =>
            ContactTerrainDistortedScene.Feature(part, new(x - 1, y, -1), new(x, y, 1), new(x + 1, y, -1));
    }
}
