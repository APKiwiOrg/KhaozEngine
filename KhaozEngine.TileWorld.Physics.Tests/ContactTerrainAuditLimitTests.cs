using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Tests.TileWorld.Physics.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Physics;

public sealed class ContactTerrainAuditLimitTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CaptureDistinguishesThePublishedDriftFromTheGlobalCeiling(bool outside)
    {
        const float drift = 1f / 8192;
        float displacement = outside ? drift + drift / 128 : drift;
        var triangle = ContactTerrainDistortedScene.Feature(0, new(-1, 0, -1), new(-1, 0, 1), new(1, 0, -1));
        var represented = ContactTerrainDistortedScene.Represented(triangle, Vector3.Zero);
        represented[2] = represented[2] with { Y = displacement };
        using var scene = new ContactTerrainDistortedScene([triangle], represented, drift, authoritative: true);
        var options = new PhysicsNavBakeOptions(0.875f, -1.25f, 1.375f, -0.75f, 0.5f, 2, 4, 0.75f, 4, 16);
        if (outside)
        {
            var error = Assert.Throws<PhysicsNavDescentEvidenceException>(() => scene.Capture(options));
            Assert.Equal(PhysicsNavDescentEvidenceReason.IdentityUnavailable, error.Reason);
            return;
        }
        var evidence = scene.Capture(options);
        Assert.Equal(1, evidence.FaceCount);
        Assert.Equal(triangle.Key, evidence.Face(0).Key);
        Assert.Empty(evidence.RawBindings.ToArray());
    }
}
