using KhaozEngine.Movement;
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
        if (expected)
            Assert.Contains(navigation.Graph.Links, link => StripSlopeScene.BesideNeighbour(navigation, link) &&
                navigation.Terrain!.Route(link) == ContactDropRoute.Terrain);
        else
            Assert.DoesNotContain(navigation.Graph.Links, link => StripSlopeScene.BesideNeighbour(navigation, link));
    }
}
