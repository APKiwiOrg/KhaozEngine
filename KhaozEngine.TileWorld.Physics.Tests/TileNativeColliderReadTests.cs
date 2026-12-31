using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Physics;
using Xunit;
using static KhaozEngine.Tests.TileWorld.Physics.TileWorldPhysicsTestData;

namespace KhaozEngine.Tests.TileWorld.Physics;

public sealed class TileNativeColliderReadTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeColliderAndGroundReadsMatchTheCapturedWorld(bool signedEdges)
    {
        var document = signedEdges ? TileColliderAnswerOracle.SignedEdgeWorld() : TileColliderAnswerOracle.SeamedWorld();
        var catalogs = Catalogs();
        var original = TileWorldColliders.Build(document, catalogs);
        var candidate = TileWorldColliders.Build(document, catalogs, options: null, capturedWorldId: null);

        Assert.Equal(original.Colliders.Count, candidate.Colliders.Count);
        Assert.Equal(TileColliderAnswerOracle.Capture(document, original),
            TileColliderAnswerOracle.Capture(document, candidate));

        var regions = document.Regions.Keys.OrderBy(r => r.Rz).ThenBy(r => r.Rx).ToArray();
        var options = new TileColliderOptions();
        using var hold = TileNativeWorld.Of(document).HoldCurrent(catalogs);
        var ground = TileNativeColliderRows.Capture(hold, regions.Length, contentId: true);
        var rows = TileNativeColliderRows.Read(hold, regions.Length, options.WallThickness, document.PlaneHeight,
            options.WalkSurfaceThickness).Rows;
        var snapshot = new TileMovementSnapshot(document, regions);

        Assert.NotEmpty(ground.Cells);
        Assert.Equal(snapshot.Ground.Fingerprint, ground.Fingerprint);
        Assert.Equal(original.MovementWorldId, ground.ContentId);
        Assert.Equal(original.Colliders.Count, rows.Length);
        for (int i = 0; i < rows.Length; i++)
        {
            var bounds = TileColliderProvenance.Capture("", original.Colliders[i]);
            Assert.Equal(Bits(bounds.AbsoluteMinimum), Bits(rows[i].Minimum));
            Assert.Equal(Bits(bounds.AbsoluteMaximum), Bits(rows[i].Maximum));
        }
        foreach (var (tile, triangles) in ground.Cells)
            Assert.Equal(snapshot.Ground.Triangles(tile.X, tile.Z).ToArray(), triangles);
    }

    static (int X, int Y, int Z) Bits(Vector3 value) =>
        (BitConverter.SingleToInt32Bits(value.X), BitConverter.SingleToInt32Bits(value.Y), BitConverter.SingleToInt32Bits(value.Z));

    [Fact]
    public void ARefusedNativeBoxCarriesItsAuthoredOwner()
    {
        var document = SlopedWorldWith("unmeasured", 1, 1);
        var placed = Assert.Single(document.AllObjects());
        var catalogs = Catalogs();
        var control = Assert.Throws<TileWorldException>(() => TileWorldColliders.Build(document, catalogs));
        var candidate = Assert.Throws<TileWorldException>(
            () => TileWorldColliders.Build(document, catalogs, options: null, capturedWorldId: null));

        Assert.Equal(TileWorldRefusal.ColliderCollisionHeightMissing, candidate.Reason);
        Assert.Equal(control.ArchetypeId, candidate.ArchetypeId);
        Assert.Equal(control.CollisionKind, candidate.CollisionKind);
        Assert.Equal(placed.Id, candidate.ObjectId);
        Assert.Equal(control.Tile, candidate.Tile);

        catalogs.Archetype("unmeasured")!.CollisionHeight = 1f;
        Assert.Contains(TileWorldColliders.Build(document, catalogs, options: null, capturedWorldId: null).Colliders,
            row => row.Kind == TileColliderKind.Object);
    }

    [Fact]
    public void ARebuiltGroundMeshUsesTheVerticesCapturedBeforeAnEdit()
    {
        var document = FlatWorld();
        var catalogs = Catalogs();
        var candidate = TileWorldColliders.Build(document, catalogs, options: null, capturedWorldId: "test");
        var ground = Assert.Single(candidate.Colliders);
        var mesh = Assert.IsType<TriangleMeshShape>(ground.Shape);
        var positions = mesh.Vertices.ToArray();
        var indices = mesh.Indices.ToArray();

        document.SetCornerHeightCm(0, 0, 0, 137);
        var updated = Assert.IsType<TriangleMeshShape>(Assert.Single(
            TileWorldColliders.Build(document, catalogs, options: null, capturedWorldId: "test").Colliders).Shape);

        Assert.NotEqual(positions[0].Y, updated.Vertices[0].Y);
        Assert.Equal(positions, mesh.Vertices);
        Assert.Equal(indices, mesh.Indices);
    }
}
