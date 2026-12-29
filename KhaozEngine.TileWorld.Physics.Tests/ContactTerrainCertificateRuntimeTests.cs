using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Tests.TileWorld.Physics.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Physics;

public class ContactTerrainCertificateRuntimeTests
{
    [Fact]
    public async Task ConcurrentPreparationPublishesImmutableCertificatesWithIndependentAttemptCorridors()
    {
        using var scene = new ContactTerrainScene(4);
        var nav = ContactTerrainRuntimeTests.Load(scene);
        var links = nav.Graph.Links.Where(link => nav.Terrain!.Route(link) == ContactDropRoute.Terrain).ToArray();
        Assert.NotEmpty(links);
        Assert.Equal(0, nav.Terrain!.CertificateCountForTests);
        await Task.WhenAll(Task.Run(nav.PrepareTerrainDescents), Task.Run(nav.PrepareTerrainDescents));
        Assert.Equal(links.Length, nav.Terrain.CertificateCountForTests);
        Assert.True(nav.Terrain.TryGet(links[0], out var certificate));
        var frame = scene.Context.NavigationFrame;
        var tuning = ContactTerrainScene.Tuning;
        var first = new ContactTerrainDropPolicy(certificate!, frame, tuning, 6);
        var second = new ContactTerrainDropPolicy(certificate!, frame, tuning, 6);
        var ordinary = MovementBoundary.Rectangle(0, -3, 5, 0);
        var a = (IMovementRouteBoundary)first.Corridor.Compose(ordinary, frame);
        var b = (IMovementRouteBoundary)second.Corridor.Compose(ordinary, frame);
        Vector3 upper = certificate!.From + Vector3.UnitY * (tuning.CapsuleHalfHeight + 0.25f);
        a.RecordSupportedCentre(upper);
        Vector3 lower = certificate.From + Vector3.UnitY * (tuning.CapsuleHalfHeight - 5.875f);
        Assert.Equal(MovementAvailability.Known, a.ProveRouteSegment(lower, Vector3.Zero, lower, out bool borrowed));
        Assert.Equal(MovementAvailability.Known, b.ProveRouteSegment(lower, Vector3.Zero, lower, out bool own));
        Assert.False(borrowed);
        Assert.True(own);
    }

    [Fact]
    public void PreparationPreservesCertificatesWithDifferentSteepFaceSets()
    {
        using var scene = new ContactTerrainScene(4);
        var navigation = ContactTerrainRuntimeTests.Load(scene);
        var prepared = navigation.Terrain!;
        var evidence = prepared.Evidence;
        var lazy = prepared.Rebind(evidence);
        var links = navigation.Graph.Links.Where(link => prepared.Route(link) == ContactDropRoute.Terrain).ToArray();
        var faces = Enumerable.Range(0, evidence.FaceCount).ToArray();
        var steepSets = new HashSet<HashSet<int>>(HashSet<int>.CreateSetComparer());

        navigation.PrepareTerrainDescents();

        foreach (var link in links)
        {
            Assert.True(lazy.TryGet(link, out var expected));
            Assert.True(prepared.TryGet(link, out var actual));
            var steep = faces.Where(expected!.Steep).ToArray();
            steepSets.Add(new(steep));
            Assert.Equal(steep, faces.Where(actual!.Steep).ToArray());
            Assert.Equal(expected.From, actual.From);
            Assert.Equal(expected.To, actual.To);

            var options = evidence.Options;
            for (int z = 0; z < evidence.Height; z++)
                for (int x = 0; x < evidence.Width; x++)
                {
                    if (evidence.StoredCoverage(x, z) == DescentCoverage.Excluded) continue;
                    var feet = new Vector3(options.MinX + (x + 0.5f) * options.CellSize, expected.To.Y,
                        options.MinZ + (z + 0.5f) * options.CellSize);
                    foreach (var entry in evidence.Column(x, z))
                        Assert.Equal(expected.Landing(entry.Face, feet), actual.Landing(entry.Face, feet));
                }
        }

        Assert.True(steepSets.Count >= 2);
    }
}
