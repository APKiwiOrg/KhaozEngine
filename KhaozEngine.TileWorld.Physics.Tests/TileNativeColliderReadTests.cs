using System;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Physics;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Physics;
using Xunit;
using static KhaozEngine.Tests.TileWorld.Physics.TileWorldPhysicsTestData;

namespace KhaozEngine.Tests.TileWorld.Physics;

[Collection("AllocSensitive")]
public sealed class TileNativeColliderReadTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeColliderAndGroundReadsMatchTheCapturedWorld(bool signedEdges)
    {
        var document = signedEdges ? TileColliderAnswerOracle.SignedEdgeWorld() : TileColliderAnswerOracle.SeamedWorld();
        var catalogs = Catalogs();
        var built = TileWorldColliders.Build(document, catalogs);

        var regions = document.Regions.Keys.OrderBy(r => r.Rz).ThenBy(r => r.Rx).ToArray();
        var options = new TileColliderOptions();
        using var hold = TileNativeWorld.Of(document).HoldCurrent(catalogs);
        var ground = TileNativeColliderRows.Capture(hold, regions.Length, contentId: true);
        var rows = TileNativeColliderRows.Read(hold, regions.Length, options.WallThickness, document.PlaneHeight,
            options.WalkSurfaceThickness).Rows;
        var snapshot = new FrozenTileMovementGround(document, regions);

        Assert.NotEmpty(ground.Cells);
        Assert.Equal(snapshot.CellCount, ground.Cells.Count);
        Assert.Equal(built.MovementWorldId, ground.ContentId);
        Assert.Equal(built.Colliders.Count, rows.Length);
        for (int i = 0; i < rows.Length; i++)
        {
            var bounds = FrozenTileColliderProvenance.Capture("", built.Colliders[i]);
            Assert.Equal(Bits(bounds.AbsoluteMinimum), Bits(rows[i].Minimum));
            Assert.Equal(Bits(bounds.AbsoluteMaximum), Bits(rows[i].Maximum));
        }
        foreach (var (tile, triangles) in ground.Cells)
            Assert.Equal(snapshot.Triangles(tile.X, tile.Z).ToArray(), triangles);
    }

    static (int X, int Y, int Z) Bits(Vector3 value) =>
        (BitConverter.SingleToInt32Bits(value.X), BitConverter.SingleToInt32Bits(value.Y), BitConverter.SingleToInt32Bits(value.Z));

    [Fact]
    public void EmptyWorldDoesNotNeedTheSuppliedCatalogToBeStaged()
    {
        var catalog = TileWorldCatalogs.LoadJson(
            """{"materials":[{"id":1,"name":"grass","color":"#808080","kind":"Ground"}],"archetypes":[]}""",
            null!);
        var document = new TileWorldDocument();

        Assert.Empty(TileWorldColliders.Build(document, catalog).Colliders);
        Assert.Empty(TileWorldColliders.Build(document, catalog, "empty").Colliders);
    }

    [Fact]
    public void ARefusedNativeBoxCarriesItsAuthoredOwner()
    {
        var document = SlopedWorldWith("unmeasured", 1, 1);
        var placed = Assert.Single(document.AllObjects());
        var catalogs = Catalogs();
        var candidate = Assert.Throws<TileWorldException>(
            () => TileWorldColliders.Build(document, catalogs));

        Assert.Equal(TileWorldRefusal.ColliderCollisionHeightMissing, candidate.Reason);
        Assert.Equal(placed.ArchetypeId, candidate.ArchetypeId);
        Assert.Equal(TileCollisionKind.Solid, candidate.CollisionKind);
        Assert.Equal(placed.Id, candidate.ObjectId);
        Assert.Equal(new TileCoord(placed.X, placed.Z, placed.Plane), candidate.Tile);

        catalogs.Archetype("unmeasured")!.CollisionHeight = 1f;
        Assert.Contains(TileWorldColliders.Build(document, catalogs).Colliders,
            row => row.Kind == TileColliderKind.Object);
    }

    [Fact]
    public async Task ARebuiltGroundMeshUsesTheVerticesCapturedBeforeAnEdit()
    {
        var capture = CaptureAndReleaseSource();
        CollectMeshes();
        Assert.False(capture.Document.IsAlive);
        Assert.False(capture.Vertices.IsAlive);
        Assert.False(capture.Indices.IsAlive);

        using var start = new Barrier(2);
        var positionsFirst = DedicatedThread.Run(() =>
        {
            start.SignalAndWait();
            var positions = capture.Mesh.Vertices;
            return (Positions: MemoryMarshal.AsBytes(positions.AsSpan()).ToArray(), Indices: capture.Mesh.Indices);
        });
        var indicesFirst = DedicatedThread.Run(() =>
        {
            start.SignalAndWait();
            var indices = capture.Mesh.Indices;
            return (Positions: MemoryMarshal.AsBytes(capture.Mesh.Vertices.AsSpan()).ToArray(), Indices: indices);
        });
        foreach (var result in await Task.WhenAll(positionsFirst, indicesFirst))
        {
            Assert.Equal(capture.ExpectedPositions, result.Positions);
            Assert.Equal(capture.ExpectedIndices, result.Indices);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (TriangleMeshShape Mesh, WeakReference Document, WeakReference Vertices, WeakReference Indices,
        byte[] ExpectedPositions, int[] ExpectedIndices) CaptureAndReleaseSource()
    {
        var document = FlatWorld();
        var catalogs = Catalogs();
        var candidate = TileWorldColliders.Build(document, catalogs, "test");
        var ground = Assert.Single(candidate.Colliders);
        var mesh = Assert.IsType<TriangleMeshShape>(ground.Shape);
        var positions = mesh.Vertices;
        var indices = mesh.Indices;

        document.SetCornerHeightCm(0, 0, 0, 137);
        var updated = Assert.IsType<TriangleMeshShape>(Assert.Single(
            TileWorldColliders.Build(document, catalogs, "test").Colliders).Shape);

        Assert.NotEqual(positions[0].Y, updated.Vertices[0].Y);
        Assert.Equal(positions, mesh.Vertices);
        Assert.Equal(indices, mesh.Indices);
        document.Native?.End();
        return (mesh, new(document), new(positions), new(indices), MemoryMarshal.AsBytes(positions.AsSpan()).ToArray(),
            indices.ToArray());
    }

    static void CollectMeshes() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
}
