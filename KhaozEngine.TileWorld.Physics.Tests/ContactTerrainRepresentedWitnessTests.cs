using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Tests.TileWorld.Physics.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Physics;

public sealed class ContactTerrainRepresentedWitnessTests
{
    const float Drift = 1f / 4096;

    [Theory]
    [InlineData(-Drift, 0, 0)]
    [InlineData(0, 0, 1)]
    [InlineData(Drift / 2, 0, 1)]
    [InlineData(Drift, 1, 1)]
    [InlineData(2 * Drift, 1, 1)]
    public void DisplacedEdgeKeepsItsActualRayWitness(float axis, int witness, int canonical)
    {
        using var scene = Scene(joined: true);
        var capture = scene.Capture(Aperture(axis));
        var raw = Assert.Single(capture.RawBindings.ToArray());
        var face = capture.Face(raw.Face);
        Assert.Equal(witness, face.Key.Part);
        Assert.Equal(canonical, (raw.CanonicalKey ?? face.Key).Part);
        Assert.True(DescentGeometry.Contains(face.Points, axis, 0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Drift / 2)]
    [InlineData(Drift)]
    public void DisplacedEdgeWithoutSourceAdjacencyRefusesTheBinding(float axis)
    {
        using var scene = Scene(joined: false);
        var error = Assert.Throws<PhysicsNavDescentEvidenceException>(() => scene.Capture(Aperture(axis)));
        Assert.Equal(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous, error.Reason);
    }

    static ContactTerrainDistortedScene Scene(bool joined)
    {
        var left = ContactTerrainDistortedScene.Feature(0, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ);
        var right = ContactTerrainDistortedScene.Feature(1, Vector3.UnitZ, Vector3.UnitX, -Vector3.UnitZ);
        var shift = new Vector3(Drift, 0, 0);
        return new([left, right],
            [.. ContactTerrainDistortedScene.Represented(left, shift), .. ContactTerrainDistortedScene.Represented(right, shift)],
            Drift, joined, authoritative: true);
    }

    static PhysicsNavBakeOptions Aperture(float axis) =>
        new(axis - 0.125f, -0.125f, axis + 0.125f, 0.125f, 0.25f, 2, 4, 0.75f, 4, 32);
}
