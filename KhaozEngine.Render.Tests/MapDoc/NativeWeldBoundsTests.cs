using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Scene;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class NativeWeldBoundsTests
{
    /// <summary>Each object is two flat walls with two corners in each half metre bucket, so 250 objects give a bucket 500.</summary>
    [Theory]
    [InlineData(8000.3, 250)]
    [InlineData(65536.305859375, 1)]
    public void MergedMesh_LiesInsideItsRegisteredBox(double x, int objects)
    {
        Vector3 Corner(int side, int y, int z) => new(20 * side, 20 * y, 20 * z);
        var closure = NativeRenderAssetFixtures.Placements(coarsestLod: NativeProxyFixtures.Coarsest(
            [Corner(1, -1, -1), Corner(1, 1, -1), Corner(1, -1, 1), Corner(-1, -1, -1), Corner(-1, -1, 1), Corner(-1, 1, -1)]));
        using var fixture = NativeSceneFixtures.SeparatedPlacements(closure, 1,
            Enumerable.Range(0, objects).Select(_ => new MapEffectiveTransform(x, .5, .5, 0, 1)).ToArray());
        fixture.Document.Bounds = new() { MinX = -64, MinZ = -64, MaxX = 66048, MaxZ = 64 };
        fixture.Document.PlayableBounds = fixture.Document.Bounds;
        float west = (float)x - 8, east = (float)x + 8;
        var scene = NativeSceneFixtures.Open(fixture, false).Acquire(new(new(WorldFrame.Origin, new(west, -8), new(east, 8), null, null,
            Enum.GetValues<MapSurfaceRole>(), null, new()), new(west, -8, -8, east, 8, 8), MapSceneChannels.Placements)).Scene!;
        using var assets = NativeMapPlacementTests.Assets(closure);
        var policy = new MapPlacementPolicy([new("walls", new HashSet<string> { "prop-a" }, [10, 20], 4, 1000, 30, 10, .5f, true)], 1000);
        using var batch = NativeMapPlacements.Prepare(scene, assets, policy, MapPlacementRouting.Create(scene, policy, new HashSet<string>()).Routing!);
        var recorder = new MapDrawRecorder();
        batch.Register(NativeMapPlacementTests.Stamp, recorder);
        var merged = Assert.Single(recorder.Snapshot().Resources, r => r.Reference.Key.PartId == "hlod");
        var resource = Assert.IsType<MapRigidResource>(merged.Payload);
        var anchor = Assert.Single(batch.Clusters).Request.Anchor;
        var corners = resource.Mesh.Vertices.Select(v => (X: anchor.X + (double)v.Position.X, Y: anchor.Y + (double)v.Position.Y, Z: anchor.Z + (double)v.Position.Z)).ToArray();
        Assert.All(corners, c => Assert.True(c.X >= merged.Bounds.MinX && c.X <= merged.Bounds.MaxX && c.Y >= merged.Bounds.MinY &&
            c.Y <= merged.Bounds.MaxY && c.Z >= merged.Bounds.MinZ && c.Z <= merged.Bounds.MaxZ, FormattableString.Invariant($"{c} is outside of {merged.Bounds}")));
    }
}
