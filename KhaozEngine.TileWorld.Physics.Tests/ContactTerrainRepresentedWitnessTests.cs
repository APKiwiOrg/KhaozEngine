using System.Linq;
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

    [Theory]
    [InlineData(Drift / 4, Drift / 8, 0)]
    [InlineData(Drift / 4, Drift / 4, 0)]
    [InlineData(Drift / 4, -Drift / 8, 3)]
    [InlineData(-Drift / 8, Drift / 4, 1)]
    public void DisplacedDiamondPreservesTheWitnessAcrossItsAuthoredPath(float x, float z, int canonical)
    {
        using var scene = Diamond();
        var capture = scene.Capture(Aperture(x, z));
        var raw = Assert.Single(capture.RawBindings.ToArray());
        var witness = capture.Face(raw.Face);
        Assert.Equal(2, witness.Key.Part);
        Assert.Equal(canonical, raw.CanonicalKey?.Part);
        Assert.True(DescentGeometry.Contains(witness.Points, x, z));
        var canonicalFace = Assert.Single(Enumerable.Range(0, capture.FaceCount).Select(capture.Face),
            face => face.Key == raw.CanonicalKey);
        Assert.False(DescentGeometry.Contains(canonicalFace.Points, x, z));
    }

    [Theory]
    [InlineData(Drift / 8, false)]
    [InlineData(Drift / 4, true)]
    public void DisplacedDiamondCannotBridgeABrokenAuthoredPath(float z, bool vertex)
    {
        using var scene = Diamond((a, b) => !Pair(a, b, 2, 3) && (!vertex || !Pair(a, b, 1, 2)));
        var error = Assert.Throws<PhysicsNavDescentEvidenceException>(() => scene.Capture(Aperture(Drift / 4, z)));
        Assert.Equal(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous, error.Reason);

        static bool Pair(int a, int b, int first, int second) =>
            a == first && b == second || a == second && b == first;
    }

    [Theory]
    [InlineData(true, 3, null)]
    [InlineData(false, 3, PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous)]
    [InlineData(true, 2, PhysicsNavDescentEvidenceReason.CapacityExceeded)]
    public void NarrowApertureRequiresACertifiedPathOutsideItsRepresentedCoverage(bool joined, int budget,
        PhysicsNavDescentEvidenceReason? refusal)
    {
        var u = new Vector3(-Drift / 2, 0, -1);
        var v = u with { Z = 1 };
        var q = u with { X = -Drift / 8 };
        var witness = ContactTerrainDistortedScene.Feature(0, u, new(-3 * Drift, 0, 0), v);
        var middle = ContactTerrainDistortedScene.Feature(1, u, v, q);
        var canonical = ContactTerrainDistortedScene.Feature(2, v, new(2 * Drift, 0, 0), q);
        var shift = new Vector3(Drift, 0, 0);
        using var scene = new ContactTerrainDistortedScene([witness, middle, canonical],
            [.. ContactTerrainDistortedScene.Represented(witness, shift), .. ContactTerrainDistortedScene.Represented(middle, Vector3.Zero),
                .. ContactTerrainDistortedScene.Represented(canonical, shift)], Drift, authoritative: true,
            adjacency: (a, b) => a + b == 1 || joined && a + b == 3, leafDrifts: [Drift, 0, Drift]);
        const float half = Drift / 32;
        var options = new PhysicsNavBakeOptions(-half, -half, half, half, 2 * half, 2, 4, 0.75f, 1, budget);
        if (refusal is { } reason)
        {
            var error = Assert.Throws<PhysicsNavDescentEvidenceException>(() => scene.Capture(options));
            Assert.Equal(reason, error.Reason);
            return;
        }
        var capture = scene.Capture(options);
        var raw = Assert.Single(capture.RawBindings.ToArray());
        Assert.Equal(witness.Key, capture.Face(raw.Face).Key);
        Assert.Equal(canonical.Key, raw.CanonicalKey);
        Assert.DoesNotContain(Enumerable.Range(0, capture.FaceCount).Select(capture.Face), f => f.Key == middle.Key);
    }

    private static ContactTerrainDistortedScene Diamond(System.Func<int, int, bool>? adjacency = null)
    {
        var northEast = ContactTerrainDistortedScene.Feature(0, Vector3.Zero, Vector3.UnitZ, Vector3.UnitX);
        var northWest = ContactTerrainDistortedScene.Feature(1, Vector3.Zero, -Vector3.UnitX, Vector3.UnitZ);
        var southWest = ContactTerrainDistortedScene.Feature(2, Vector3.Zero, -Vector3.UnitZ, -Vector3.UnitX);
        var southEast = ContactTerrainDistortedScene.Feature(3, Vector3.Zero, Vector3.UnitX, -Vector3.UnitZ);
        var shift = new Vector3(Drift / 2, 0, Drift / 2);
        return new([northEast, northWest, southWest, southEast],
            [.. ContactTerrainDistortedScene.Represented(northEast, shift),
                .. ContactTerrainDistortedScene.Represented(northWest, shift),
                .. ContactTerrainDistortedScene.Represented(southWest, shift),
                .. ContactTerrainDistortedScene.Represented(southEast, shift)],
            Drift, authoritative: true, adjacency: adjacency);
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

    static PhysicsNavBakeOptions Aperture(float x, float z = 0) =>
        new(x - 0.125f, z - 0.125f, x + 0.125f, z + 0.125f, 0.25f, 2, 4, 0.75f, 4, 32);
}
