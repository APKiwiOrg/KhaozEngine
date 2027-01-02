using System;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Physics;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Scene;
using KhaozEngine.Tests.MapDoc.Storage;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Physics;

/// <summary>How R2's compiled terrain faces become bounded, one-sided physics mesh chunks.</summary>
public class MapTerrainPhysicsTests
{
    [Theory]
    [Trait("Issue", "2439")]
    [InlineData(false)]
    [InlineData(true)]
    public void TerrainPhysicsAndSupportBoundsReuseTheSourceOfBothWalls(bool supportBounds)
    {
        using var fixture = NativeSceneFixtures.Create("terrain-wall");
        NativeSceneFixtures.AddSecondWallOnSameSource(fixture.Document.Surfaces);
        var resources = MapPrefabResolver.Expand(fixture.Document, fixture.Assets);
        long before = MapBoundarySurface.ThreadPatchWalks;
        if (supportBounds)
        {
            Assert.Equal(4.25, MapPrefabSupportBounds.Bounds(resources).MaxY);
        }
        else
        {
            using var terrain = MapTerrainPhysics.Compile(resources.CompleteView(), new());
            Assert.Equal(8, terrain.Chunks.SelectMany(chunk => chunk.TriangleRoles).Count(role => role == MapFaceRole.Wall));
        }
        Assert.Equal(1, MapBoundarySurface.ThreadPatchWalks - before);
    }

    /// <summary>One wall takes its upper heights from a ceiling beside the window, one runs through the window from far away to far away, one cuts its corner, and one passes it with the box around its lines over the window. Another hangs far away on a chain that the portal of the window names, and it is not solid here.</summary>
    [Fact]
    public void AWindow_GivesItsOwnWallsAndNoGroundBesideIt()
    {
        var view = MapScopedSurfaces.Acquire(MapDocumentSurfaceSource.Capture(WindowGroundFixtures.Document()), ScopeFixtures.Around(WorldFrame.Origin, 1, 0.5f, 0.25f), []);
        using var terrain = MapTerrainPhysics.Compile(view, new());
        string[] mine = [MapTerrainPhysics.PatchChunkPrefix(WindowGroundFixtures.Near), MapTerrainPhysics.StripChunkPrefix("wall"), MapTerrainPhysics.StripChunkPrefix("across"), MapTerrainPhysics.StripChunkPrefix("over-the-corner"), MapTerrainPhysics.StripChunkPrefix("past-the-corner")];
        Assert.All(mine, prefix => Assert.Contains(terrain.Chunks, chunk => chunk.ChunkId.StartsWith(prefix, StringComparison.Ordinal)));
        Assert.All(terrain.Chunks, chunk => Assert.Contains(mine, prefix => chunk.ChunkId.StartsWith(prefix, StringComparison.Ordinal)));
    }

    /// <summary>A window finds ground up to one cell beside it, and that patch is solid with its wall or not at all.</summary>
    [Theory]
    [InlineData(94, false)]
    [InlineData(126.5f, false)]
    [InlineData(127.5f, true)]
    [InlineData(128.5f, true)]
    public void APatchAtTheEndOfAWindow_IsSolidWithItsWallOrNotAtAll(float end, bool solid)
    {
        using var fixture = GroundRowFixtures.WithWall();
        using var terrain = MapTerrainPhysics.Compile(GroundRowFixtures.Window(fixture, false, 32, end).SurfaceView, new());
        bool Has(string prefix) => terrain.Chunks.Any(chunk => chunk.ChunkId.StartsWith(prefix, StringComparison.Ordinal));
        Assert.Equal(solid, Has(MapTerrainPhysics.PatchChunkPrefix(new(GroundRowFixtures.Floor, 2, 0))));
        Assert.Equal(solid, Has(MapTerrainPhysics.StripChunkPrefix(GroundRowFixtures.Wall)));
    }

    [Fact]
    public void StackedCaveFloorsAndCeilings_PhysicalHalf()
    {
        var set = MapTerrainPhysics.Compile(NativeWorldFixtures.StackedCave().View, new MapTerrainChunkPolicy());
        var roles = set.Chunks.SelectMany(c => c.TriangleRoles).Distinct().ToList();
        Assert.Contains(MapFaceRole.SupportFloor, roles);
        Assert.Contains(MapFaceRole.Ceiling, roles);
        Assert.Contains(MapFaceRole.Wall, roles);
        foreach (var chunk in set.Chunks)
            for (int t = 0; t < chunk.TriangleOwners.Count; t++)
                Assert.True(NativeWorldFixtures.BackendFrontAlongCompiledNormal(chunk, t));
    }

    [Fact]
    public void ChunksRespectTheCap_AndEveryTriangleHasItsFace()
    {
        var f = NativeWorldFixtures.FinePatch();
        var set = MapTerrainPhysics.Compile(f.View, new MapTerrainChunkPolicy(64));
        Assert.All(set.Chunks, c => Assert.InRange(c.TriangleOwners.Count, 1, 64));
        Assert.Equal(f.CompiledFaceCount, set.Chunks.Sum(c => c.TriangleOwners.Count));
        Assert.Equal(f.CompiledFaceCount, set.Chunks.SelectMany(c => c.TriangleOwners).Distinct().Count());
    }

    [Fact]
    public void LegacyFallbackCells_EmitNoTriangles()
    {
        var f = NativeWorldFixtures.LegacyExteriorWithFallback();
        var set = MapTerrainPhysics.Compile(f.View, new MapTerrainChunkPolicy());
        Assert.Equal(f.FallbackCellCount, set.LegacyFallbackCellsSkipped);
        Assert.DoesNotContain(set.Chunks.SelectMany(c => c.TriangleOwners), f.IsFallbackFace);
    }

    [Fact]
    public void DenseCell_RefusesWithPhysicsChunkCapacity()
    {
        var view = NativeWorldFixtures.DenseCell().View;
        var error = Assert.Throws<MapDocumentException>(() => MapTerrainPhysics.Compile(view, new MapTerrainChunkPolicy(129)));
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, error.Reason);
        Assert.Equal("MaxTrianglesPerChunk", error.Budget);
        Assert.Equal(new MapPatchKey("dense", 0, 0), error.Patch);
        Assert.Equal(0, error.SlotCell);
        Assert.Equal(0, error.CellX);
        Assert.Equal(0, error.CellZ);
        Assert.Equal(130, error.ActualCount);
        Assert.Equal(129, error.Limit);
        var control = MapTerrainPhysics.Compile(view, new MapTerrainChunkPolicy(130));
        Assert.Equal(130, Assert.Single(control.Chunks).TriangleOwners.Count);
    }

    [Fact]
    public void LongStripsAndHighLegacyTerrain_StayWithinTheFeatureQueryExtent()
    {
        foreach (var f in new[] { NativeWorldFixtures.LongWallStrip(lengthMetres: 300f), NativeWorldFixtures.LongWallStrip(lengthMetres: 129f), NativeWorldFixtures.HighLegacyPatch(heightMetres: 180f) })
        {
            var set = MapTerrainPhysics.Compile(f.View, new MapTerrainChunkPolicy());
            Assert.All(set.Chunks, c => Assert.All(c.Shape.Vertices, v => Assert.True(MathF.Abs(v.X) <= 64 && MathF.Abs(v.Y) <= 64 && MathF.Abs(v.Z) <= 64)));
            Assert.Equal(f.CompiledFaceCount, set.Chunks.Sum(c => c.TriangleOwners.Count));
        }
    }

    [Fact]
    public void TwoSidedStrip_ChunksEachSideSeparately()
    {
        var set = MapTerrainPhysics.Compile(NativeWorldFixtures.TwoSidedStrip().View, new MapTerrainChunkPolicy());
        Assert.All(set.Chunks, c => Assert.Single(c.TriangleOwners.Select(k => k.Side).Distinct()));
        Assert.Contains(set.Chunks, c => c.ChunkId.EndsWith("/Front", StringComparison.Ordinal));
        Assert.Contains(set.Chunks, c => c.ChunkId.EndsWith("/Back", StringComparison.Ordinal));
    }

    [Fact]
    public void PatchFaceThatFitsNoAnchor_KeepsAChunkOfItsOwnUnderTheSplitGrammar()
    {
        var f = NativeWorldFixtures.TallCornerCell();
        var set = MapTerrainPhysics.Compile(f.View, new MapTerrainChunkPolicy());
        AssertEveryFaceOnceWithUniqueIds(f, set);
        Assert.Equal(new[] { "tall-corner/0,0/0,0,1/0.0", "tall-corner/0,0/0,0,1/1.0" }, set.Chunks.Select(c => c.ChunkId));
        Assert.All(set.Chunks, c =>
        {
            Assert.Matches(@"^[^/]+/-?\d+,-?\d+/\d+,\d+,\d+/\d+\.\d+$", c.ChunkId);
            Assert.Single(c.TriangleOwners);
            Assert.Contains(c.Shape.Vertices, v => MathF.Abs(v.Y) > 64);
        });
    }

    [Fact]
    public void StripSegmentThatFitsNoAnchor_SplitsByFaceUnderTheStripGrammar()
    {
        var f = NativeWorldFixtures.LongSegmentStrip();
        var set = MapTerrainPhysics.Compile(f.View, new MapTerrainChunkPolicy());
        AssertEveryFaceOnceWithUniqueIds(f, set);
        var strip = set.Chunks.Where(c => c.ChunkId.StartsWith("long-segment/", StringComparison.Ordinal)).ToList();
        Assert.Equal(new[] { "long-segment/0.0/Front", "long-segment/0.1/Front" }, strip.Select(c => c.ChunkId));
        Assert.All(strip, c =>
        {
            Assert.Matches(@"^[^/]+/\d+\.\d+/Front$", c.ChunkId);
            Assert.Single(c.TriangleOwners);
            Assert.Contains(c.Shape.Vertices, v => MathF.Abs(v.X) > 64);
        });
        Assert.All(set.Chunks.Except(strip), c => Assert.Matches(@"^long-segment-yard/-?\d+,-?\d+/\d+,\d+,\d+$", c.ChunkId));
    }

    [Theory]
    [InlineData(63, false)]
    [InlineData(64, true)]
    [InlineData(1024, true)]
    [InlineData(1025, false)]
    public void PolicyCap_IsValidFrom64To1024(int cap, bool valid)
    {
        var view = NativeWorldFixtures.FinePatch().View;
        if (valid) Assert.NotEmpty(MapTerrainPhysics.Compile(view, new MapTerrainChunkPolicy(cap)).Chunks);
        else
        {
            var error = Assert.Throws<MapWorldBuildRangeException>(() => MapTerrainPhysics.Compile(view, new MapTerrainChunkPolicy(cap)));
            Assert.IsAssignableFrom<ArgumentOutOfRangeException>(error);
            Assert.Equal("policy", error.ParamName);
            Assert.Null(error.ActualValue);
            Assert.Equal(MapDocumentRefusal.ValueOutsideRange, error.Reason);
            Assert.Equal("MaxTrianglesPerChunk", error.FieldPath);
            Assert.Equal(cap, error.ActualInteger);
            Assert.Equal(64, error.MinimumInteger);
            Assert.Equal(1024, error.MaximumInteger);
            Assert.NotEmpty(MapTerrainPhysics.Compile(view, new MapTerrainChunkPolicy(cap < 64 ? 64 : 1024)).Chunks);
        }
    }

    static void AssertEveryFaceOnceWithUniqueIds(TerrainFixture f, MapTerrainChunkSet set)
    {
        Assert.Equal(f.CompiledFaceCount, set.Chunks.Sum(c => c.TriangleOwners.Count));
        Assert.Equal(f.CompiledFaceCount, set.Chunks.SelectMany(c => c.TriangleOwners).Distinct().Count());
        Assert.Equal(set.Chunks.Count, set.Chunks.Select(c => c.ChunkId).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void IncompleteViewAndUnresolvedChain_Refuse()
    {
        var incomplete = Assert.Throws<MapDocumentException>(() =>
            MapTerrainPhysics.Compile(NativeWorldFixtures.IncompleteView(), new MapTerrainChunkPolicy()));
        Assert.Equal(MapDocumentRefusal.AcquisitionIncomplete, incomplete.Reason);
        Assert.Equal(KhaozEngine.MapDoc.Storage.MapAcquireStatus.Incomplete, incomplete.AcquireStatus);
        Assert.Equal("CompileTerrainPhysics", incomplete.Operation);
        MapDocumentException error = Assert.Throws<MapDocumentException>(() =>
            MapTerrainPhysics.Compile(NativeWorldFixtures.UnresolvedStripView(), new MapTerrainChunkPolicy()));
        Assert.Equal(MapDocumentRefusal.PhysicsWallChainUnresolved, error.Reason);
        Assert.Equal("unresolved-upper", error.RecordId);
        Assert.Equal(new MapPatchKey("unresolved-yard", 0, 0), error.Patch);
        Assert.NotEmpty(MapTerrainPhysics.Compile(NativeWorldFixtures.UnresolvedStripView(includeLid: true), new MapTerrainChunkPolicy()).Chunks);
    }
}
