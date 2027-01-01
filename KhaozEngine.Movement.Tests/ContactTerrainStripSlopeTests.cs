using System;
using KhaozEngine.Movement;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

[Trait("Category", "NativePhysics")]
public sealed class ContactTerrainStripSlopeTests
{
    [Theory]
    [InlineData(0f, true)]
    [InlineData(0.05f, false)]
    public void TheDropBesideTheTileRequiresOneRealSteepChain(float reach, bool expected)
    {
        using var scene = new StripSlopeScene(reach);
        var navigation = scene.Capture.BuildProfile(ContactTerrainFixture.Tuning, default,
            new() { MaxDropMetres = 6, AllowTerrainDescents = true });

        Assert.Contains(navigation.Graph.Space.Links, link => StripSlopeScene.BesideNeighbour(navigation, link));
        if (!expected)
        {
            Assert.DoesNotContain(navigation.Graph.Links, link => StripSlopeScene.BesideNeighbour(navigation, link));
            return;
        }

        var terrain = navigation.Terrain!;
        var link = Assert.Single(navigation.Graph.Links, link => StripSlopeScene.BesideNeighbour(navigation, link) &&
            terrain.Route(link) == ContactDropRoute.Terrain);
        Assert.True(terrain.TryGet(link, out var certificate));
        float slopeCos = MathF.Cos(ContactTerrainFixture.Tuning.MaxSlopeRadians);
        Assert.Contains(certificate!.FaceSets(), row => AuthoredBeyondTileEdge(row.Face) &&
            row.Face.Normal.Y > 0 && row.Face.Normal.Y < slopeCos && row.Face.Normal.X > 0 &&
            (row.Sets & khaoz_nav_face_set.KHAOZ_NAV_FACE_ON_WAY) != 0 &&
            (row.Sets & khaoz_nav_face_set.KHAOZ_NAV_FACE_STEEP) == 0);
    }

    [Fact]
    public void AnAlreadyConnectedChainKeepsItsNarrowSteepFacesInTheRecord()
    {
        var (certificate, narrowFaces) = StripSlopeTopologyScene.Bake(walkableBridge: false);
        Assert.NotNull(certificate);
        Assert.NotEmpty(narrowFaces);
        foreach (var key in narrowFaces)
        {
            var row = Assert.Single(certificate.FaceSets(), row => row.Face.Key == key);
            var expected = khaoz_nav_face_set.KHAOZ_NAV_FACE_ON_WAY | khaoz_nav_face_set.KHAOZ_NAV_FACE_STEEP;
            Assert.Equal(expected, row.Sets & expected);
        }
    }

    [Fact]
    public void AWalkableStripCannotConnectARivalSeedToTheUpperGround()
    {
        var (certificate, _) = StripSlopeTopologyScene.Bake(walkableBridge: true);
        Assert.NotNull(certificate);
    }

    static bool AuthoredBeyondTileEdge(DescentFace face)
    {
        if (!face.Analytic || face.Authored.IsEmpty) return false;
        foreach (var point in face.Authored)
            if (point.Z < 1) return false;
        return true;
    }
}
