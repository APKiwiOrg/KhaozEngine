using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Tests.TileWorld.Physics.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Physics;

public sealed class ContactTerrainAuthoredAddressTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PublicBepuCaptureRequiresTheOriginalAnalyticTriangleAtTheRayAxis(bool mismatched)
    {
        var authored = ContactTerrainDistortedScene.Feature(0, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ);
        using var scene = new ContactTerrainDistortedScene([authored],
            ContactTerrainDistortedScene.Represented(authored, Vector3.Zero), 0, originalInterfaceOnly: true,
            describe: (axis, face) => mismatched && axis == new Vector2(-0.5f, 0) ? face with { A = face.A + Vector3.UnitX } : face, world: ContactTerrainDistortedScene.CreateBepuControl());
        var options = new PhysicsNavBakeOptions(-0.625f, -0.125f, -0.375f, 0.125f, 0.25f, 2, 4, 0.75f, 4, 32);
        if (mismatched)
        {
            var error = Assert.Throws<PhysicsNavDescentEvidenceException>(() => scene.CapturePublic(options));
            Assert.Equal(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous, error.Reason);
            return;
        }
        using var bake = scene.CapturePublic(options);
        var evidence = Assert.IsType<PhysicsNavDescentEvidence>(bake.DescentEvidence);
        var binding = Assert.Single(evidence.RawBindings.ToArray());
        Assert.Equal(authored.Key, evidence.Face(binding.Face).Key);
    }

    [Fact]
    public void DriftedEndpointMustMatchTheAuthenticatedAuthoredTriangle()
    {
        const float drift = 1f / 4096;
        var authored = ContactTerrainDistortedScene.Feature(0, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ);
        using var scene = new ContactTerrainDistortedScene([authored],
            ContactTerrainDistortedScene.Represented(authored, Vector3.Zero), drift, authoritative: true,
            describe: (axis, face) => axis == new Vector2(-0.5f, 0) ? face with { A = face.A + Vector3.UnitX * (drift / 2) } : face, world: ContactTerrainDistortedScene.CreateBepuControl());
        var options = new PhysicsNavBakeOptions(-0.625f, -0.125f, -0.375f, 0.125f, 0.25f, 2, 4, 0.75f, 4, 32);
        var error = Assert.Throws<PhysicsNavDescentEvidenceException>(() => scene.Capture(options));
        Assert.Equal(PhysicsNavDescentEvidenceReason.IdentityUnavailable, error.Reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OverlappingDriftEnvelopesRequireAnAuthoritativeTriangleAddress(bool authoritative)
    {
        const float h = 1f / 4096, displacement = 5 * h / 4;
        var north = ContactTerrainDistortedScene.Feature(0, Vector3.Zero, Vector3.UnitX, new(0.5f, 0, h));
        var south = ContactTerrainDistortedScene.Feature(1, Vector3.UnitX, Vector3.Zero, new(0.5f, 0, -h));
        Vector3[] represented =
        [
            .. ContactTerrainDistortedScene.Represented(north, new(0, 0, -displacement)),
            .. ContactTerrainDistortedScene.Represented(south, Vector3.Zero),
        ];
        using var scene = new ContactTerrainDistortedScene([north, south], represented, displacement, authoritative: authoritative, world: ContactTerrainDistortedScene.CreateBepuControl());
        var options = new PhysicsNavBakeOptions(-0.5f, -0.5f, 1.5f, 0.5f, 0.5f, 2, 4,
            ContactTerrainScene.Tuning.MaxSlopeRadians, 16, 64);
        if (authoritative)
        {
            var evidence = scene.Capture(options);
            Assert.Equal(2, evidence.FaceCount);
            Assert.Equal(north.Key, evidence.Face(0).Key);
            Assert.Equal(south.Key, evidence.Face(1).Key);
            return;
        }
        var error = Assert.Throws<PhysicsNavDescentEvidenceException>(() => scene.Capture(options));
        Assert.Equal(PhysicsNavDescentEvidenceReason.IdentityUnavailable, error.Reason);
    }

    [Fact]
    public void AnAlternateKeyWithTwoVertexMatchingsStillMakesTheAddressAmbiguous()
    {
        const float drift = 1f / 4096;
        var apex = new Vector3(0, 0, -1);
        var ambiguous = ContactTerrainDistortedScene.Feature(0, new(drift / 4, 0, 0), new(3 * drift / 4, 0, 0), apex);
        var unique = ContactTerrainDistortedScene.Feature(1, new(-drift / 2, 0, 0), new(1.5f * drift, 0, 0), apex);
        var installed = ContactTerrainDistortedScene.Feature(0, Vector3.Zero, new(drift, 0, 0), apex);
        using var scene = new ContactTerrainDistortedScene([ambiguous, unique],
            ContactTerrainDistortedScene.Represented(installed, Vector3.Zero), drift, world: ContactTerrainDistortedScene.CreateBepuControl());
        var options = new PhysicsNavBakeOptions(-0.5f, -1f, 0.5f, 0.5f, 0.5f, 2, 4, 0.75f, 16, 64);
        var error = Assert.Throws<PhysicsNavDescentEvidenceException>(() => scene.Capture(options));
        Assert.Equal(PhysicsNavDescentEvidenceReason.IdentityUnavailable, error.Reason);
    }
}
