using System;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Scene;
using KhaozEngine.Tests.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Foliage;

/// <summary>All ground names one outdoor space, which stands in a patch far away. What else that patch stores is no matter of a window here.</summary>
public sealed class FarPatchWindowTests
{
    public enum Stored { NothingElse, AChainOnAnotherSurface, AStripOfANearChain, AFootprintOnNeededGround }

    [Theory]
    [InlineData(Stored.NothingElse, false)]
    [InlineData(Stored.AChainOnAnotherSurface, false)]
    [InlineData(Stored.AChainOnAnotherSurface, true)]
    [InlineData(Stored.AStripOfANearChain, false)]
    [InlineData(Stored.AStripOfANearChain, true)]
    [InlineData(Stored.AFootprintOnNeededGround, false)]
    [InlineData(Stored.AFootprintOnNeededGround, true)]
    public void AWindow_GivesItsSceneAndItsPlants(Stored stored, bool tiled)
    {
        FoliageFixture map = Map(stored);
        using var saved = WindowFoliageFixtures.Scene(map);
        MapSceneSource source = NativeSceneFixtures.Open(saved, tiled);
        MapFoliageLayer layer = map.Document.Foliage!.Layers[0];
        foreach (MapSceneScope scope in layer.ChunkDigests.Select(c => WindowFoliageFixtures.Scope(layer, c.Key)).Append(WindowFoliageFixtures.Scope(-3, -5, 67, -1)))
        {
            var scene = source.Acquire(scope);
            Assert.True(scene.Status == MapSceneStatus.CompleteForScope, string.Join("|", scene.Findings));
            var plants = MapFoliageGenerationContext.CaptureWindow(source, scope);
            Assert.True(plants.Status == MapFoliageStatus.Complete, string.Join("|", plants.Findings));
        }
    }

    /// <summary>A window reads the patch of the mask's owner for another record. The mask stands as far away as its owner.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheMaskOfAFarRecord_ClearsNothingHere(bool tiled)
    {
        int free = Plants(tiled), masked = Plants(tiled, new MapFoliageMask("far-mask", FoliageFixtures.Owner("ledge-edge", MapPrefabChildKind.Record),
            FoliageFixtures.Surface("floor"), MapFoliageClearanceKind.Solid, new(-100, -100, 100, 100)));
        Assert.NotEqual(0, free);
        Assert.Equal(free, masked);
    }

    static int Plants(bool tiled, params MapFoliageMask[] masks)
    {
        FoliageFixture map = Map(Stored.AChainOnAnotherSurface);
        MapFoliageLayer layer = FoliageFixtures.ClearanceLayer(map.Document.Foliage!.Layers[0], masks: masks, ordinals: [new("floor", 0)], edge: 0);
        map.Document.Foliage = new(1, [layer]);
        map.Document.NativeResourceTransforms = [new(MapPrefabChildKind.Record, "ledge-edge", new(1280, 0, 0, 0, 1), new string('a', 64))];
        using var saved = WindowFoliageFixtures.Scene(map);
        MapSceneScope scope = WindowFoliageFixtures.Scope(-3, -5, 67, -1);
        var plants = MapFoliageGenerationContext.CaptureWindow(NativeSceneFixtures.Open(saved, tiled), scope);
        Assert.True(plants.Status == MapFoliageStatus.Complete, string.Join("|", plants.Findings));
        return plants.Context!.ChunksFor(layer.Id).Sum(key => MapFoliageDistribution.GenerateInstances(plants.Context, layer.Id, key, new()).Count);
    }

    static FoliageFixture Map(Stored stored)
    {
        FoliageFixture map = FoliageFixtures.Create();
        MapSurfaceSet set = map.Document.Surfaces;
        MapSurfacePatch[] ground = [.. set.Patches.Values.Where(p => p.Key.SurfaceId == "floor")];
        MapSurfacePatch far = Add("floor", MapSurfaceRole.SupportFloor, 100), ledge = Add("ledge", MapSurfaceRole.SupportFloor, 400);
        MapSurfacePatch store = stored == Stored.AFootprintOnNeededGround ? ground.MaxBy(p => p.Key.SlotX)! : far;
        var outside = new MapRecordRef("outside", store.Key);
        store.Records.Add(Exterior(outside.Id));
        foreach (MapSurfacePatch patch in ground) patch.Records.Add(Cell("open-" + patch.Key.SlotX + "-" + patch.Key.SlotZ, outside, patch, 0));
        switch (stored)
        {
            case Stored.AChainOnAnotherSurface: far.Records.Add(Edge("ledge-edge", ledge)); break;
            case Stored.AStripOfANearChain:
                MapSurfacePatch vault = Add("vault", MapSurfaceRole.Ceiling, 700), near = ground.MinBy(p => Math.Abs(p.Key.SlotX) + Math.Abs(p.Key.SlotZ))!;
                near.Records.Add(Edge("low", ledge));
                vault.Records.Add(Edge("high", vault));
                far.Records.Add(new MapWallStrip("far-wall", new("low", near.Key), new("high", vault.Key), MapStripFacing.TwoSided, 10));
                break;
            case Stored.AFootprintOnNeededGround:
                ledge.Records.Add(Exterior("deck"));
                ledge.Records.Add(Cell("deck-cell", new("deck", ledge.Key), store, store.Width - 1));
                break;
        }
        FoliageFixtures.Rehash(map.Document);
        return map;

        MapSurfacePatch Add(string surface, MapSurfaceRole role, int height)
        {
            var added = new MapSurfaceSet();
            WaterFixtures.Surface(added, surface, role, MapLatticeFrame.ImportedMetreCentimetre, 1280, 0, 1288, 8, (_, _) => height);
            var (key, patch) = added.Patches.Single();
            for (int i = 0; i < patch.Cells.Length; i++) patch.Cells[i] = patch.Cells[i] with { Underlay = 10 };
            set.Patches.Add(key, patch);
            if (set.Refs.TrueForAll(s => s.Id != surface)) set.Refs.AddRange(added.Refs);
            return patch;
        }
    }

    static MapSpaceDoc Exterior(string id) => new(id, MapSpaceKind.Exterior, null, null, [], [], [], []);
    static MapSpaceFootprint Cell(string id, MapRecordRef space, MapSurfacePatch patch, int x) => new(id, space, patch.Key,
        [patch.CellMinZ * 64 + patch.CellMinX + x], new(MapBoundKind.SupportFloor, "floor", null), new(MapBoundKind.OpenTop, null, null));
    static MapBoundaryChain Edge(string id, MapSurfacePatch patch) => new(id, MapChainKind.SurfaceEdge, patch.Key,
        [.. new[] { 1281, 1283 }.Select(x => new MapChainVertex(new(patch.Key.SurfaceId, MapLatticeAddress.Corner(x, 0)), null))]);
}
