using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Scene;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

/// <summary>A window draws the patches that it lies over. A patch that it only read gives its paint to the fade at a common edge.</summary>
public sealed class NativeMapWindowGroundTests
{
    static readonly MapFramePoint Centre = new(WorldFrame.Origin, new(96, 2, -.5f));

    /// <summary>Where the outdoors touches the next patch, the window reads that patch. Where it does not, only the scene holds it, as it draws further than the window reads.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void WindowsSideBySide_DrawTheirCommonPatchAlike(bool tiled, bool touching)
    {
        using var fixture = Row(touching);
        using var west = Window(fixture, tiled, 32, 94, drawn: touching ? 0 : 36);
        using var east = Window(fixture, tiled, 98, 160);
        Assert.Equal(touching ? [0, 1, 2] : [0, 1], west.Read);
        Assert.Contains(2, west.Held);
        Assert.Equal([0, 1], west.Drawn);
        Assert.Equal(touching ? [0, 1, 2, 3] : [0, 1, 2], east.Read);
        Assert.Equal([1, 2], east.Drawn);
        Assert.NotEmpty(west.Parts(1));
        foreach (var (left, right) in west.Parts(1).Zip(east.Parts(1), Tuple.Create))
            NativeMapTerrainFeatherIndexTests.AssertMeshBits(left, right);
        Assert.Equal(west.Parts(1).Count, east.Parts(1).Count);
    }

    /// <summary>A known fault: without a cell at the border nobody brings the next patch, so the western window draws the common patch without the fade into it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WindowsSideBySide_WithNoCellAtTheBorder_DoNotDrawItAlikeYet_Issue2590(bool tiled)
    {
        using var fixture = Row(touching: false);
        using var west = Window(fixture, tiled, 32, 94);
        using var east = Window(fixture, tiled, 98, 160);
        Assert.Equal([0, 1], west.Held);
        Assert.Equal([0, 1, 2], east.Held);
        MapTerrainResource left = Assert.Single(west.Parts(1)), right = Assert.Single(east.Parts(1));
        Assert.Equal(left.FaceKeys, right.FaceKeys);
        Assert.False(MemoryMarshal.AsBytes(left.BorrowMesh.Vertices.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(right.BorrowMesh.Vertices.AsSpan())));
    }

    /// <summary>The wall stands in a patch that the western window only read, and its chains in one that it did not read.</summary>
    [Fact]
    public void AWallOfAPatchBesideTheWindow_IsLeftToTheWindowOverIt()
    {
        using var fixture = Row(touching: true);
        var patches = fixture.Document.Surfaces.Patches;
        MapPatchKey third = new("ground", 2, 0), last = new("ground", 3, 0);
        MapBoundaryChain Chain(string id, int? height) => new(id, height is null ? MapChainKind.SurfaceEdge : MapChainKind.Authored, height is null ? last : null,
            [new(new("ground", MapLatticeAddress.Corner(194, 0)), height), new(new("ground", MapLatticeAddress.Corner(196, 0)), height)]);
        patches[last].Records.AddRange([Chain("low", null), Chain("high", 400)]);
        patches[third].Records.Add(new MapWallStrip("wall", new("low", last), new("high", last), MapStripFacing.TwoSided, 10));
        GroundRowFixtures.Refresh(fixture);
        using var west = Window(fixture, false, 32, 94);
        using var east = Window(fixture, false, 98, 160);
        Assert.DoesNotContain("wall", west.Owners);
        Assert.Contains("wall", east.Owners);
    }

    /// <summary>A window finds ground up to one cell beside it, and draws that patch with its wall or not at all.</summary>
    [Theory]
    [InlineData(94, false)]
    [InlineData(126.5f, false)]
    [InlineData(127.5f, true)]
    [InlineData(128.5f, true)]
    public void APatchAtTheEndOfAWindow_IsDrawnWithItsWallOrNotAtAll(float end, bool drawn)
    {
        using var fixture = Textured(GroundRowFixtures.WithWall());
        using var window = Window(fixture, false, 32, end);
        Assert.Equal(drawn, window.Drawn.Contains(2));
        Assert.Equal(drawn, window.Owners.Contains(GroundRowFixtures.Wall));
    }

    static NativeSceneFixture Textured(NativeSceneFixture fixture)
    {
        var (closure, _) = NativeRenderAssetFixtures.TexturelessMaterials(3);
        fixture.Document.NativeAssets = closure.Roots.ToList();
        return fixture with { Assets = closure };
    }

    static NativeSceneFixture Row(bool touching) => Textured(GroundRowFixtures.Create(touching));

    static DrawnWindow Window(NativeSceneFixture fixture, bool tiled, float west, float east, float drawn = 0)
    {
        var scene = GroundRowFixtures.Window(fixture, tiled, west, east, drawn);
        var proofs = MapRenderExtentValidator.Validate(fixture.Assets, [], new(new())).Proofs!;
        using var input = MapPreparedInputLease.LoadSelected(fixture.Assets, [], ["mat-0", "mat-1", "mat-2"], proofs, new(new())).Input!;
        return new(scene, NativeMapTerrain.Prepare(scene, input, new Dictionary<ushort, string> { [10] = "mat-0", [11] = "mat-1", [12] = "mat-2" }));
    }

    sealed class DrawnWindow(MapScopedScene scene, MapTerrainRenderBatch batch) : IDisposable
    {
        readonly IReadOnlyList<MapPreparedResource> _resources = Record(batch);
        internal IReadOnlyList<long> Read { get; } = [.. scene.SurfaceView.Witness.Present.Select(p => p.Key.SlotX).Order()];
        internal IReadOnlyList<long> Held { get; } = [.. scene.Surfaces.Patches.Keys.Select(k => k.SlotX).Order()];
        internal IReadOnlyList<long> Drawn => [.. batch.CanonicalFaces.Select(f => f.Face.Key.Patch?.SlotX).OfType<long>().Distinct().Order()];
        internal IReadOnlyList<string> Owners => [.. batch.CanonicalFaces.Select(f => f.Face.Key.OwnerId).Distinct()];
        internal IReadOnlyList<MapTerrainResource> Parts(int slot) => [.. _resources.Where(r =>
            r.Reference.Key.PartId.StartsWith(FormattableString.Invariant($"patch/{slot}/"), StringComparison.Ordinal)).Select(r => (MapTerrainResource)r.Payload)];
        static IReadOnlyList<MapPreparedResource> Record(MapTerrainRenderBatch batch)
        {
            var recorder = new MapDrawRecorder();
            batch.Register(new("closure", "source", "scope", "policy", 7), recorder);
            batch.Record(new(Centre.Frame, Centre, MapRoofMode.Auto, 2, 17, Centre), recorder);
            return recorder.Snapshot().Resources;
        }
        public void Dispose() => batch.Dispose();
    }
}
