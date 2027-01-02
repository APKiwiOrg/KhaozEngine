using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Terrain;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWindowOracleTests
{
    const int WholeLimit = 1_048_576;
    internal static readonly MapQueryLimits WholeQuery = new(WholeLimit, WholeLimit, WholeLimit, WholeLimit, WholeLimit, WholeLimit)
    {
        Refinement = new(WholeLimit, WholeLimit, WholeLimit, WholeLimit, WholeLimit, WholeLimit),
    };

    [Theory]
    [InlineData("fine-ring", .25f, -.9f, 82f, -.1f, MapSceneChannels.Water)]
    [InlineData("rim-wall", 1f, -1.5f, 1279.5f, -.25f, MapSceneChannels.All)]
    [InlineData("rim-chain", 0f, -2f, 1279.5f, 1f, MapSceneChannels.All)]
    [InlineData("rim-chain-turned", 0f, -1000f, 84f, 1f, MapSceneChannels.All)]
    [InlineData("rim-ground", -74.5f, -69f, -64.5f, -59f, MapSceneChannels.All)]
    [InlineData("paint-gap", 1f, -4f, 4f, -1f, MapSceneChannels.Placements)]
    [InlineData("rim-seat", 63.25f, -.75f, 63.75f, -.25f, MapSceneChannels.All)]
    public void TheWindowGivesTheSameAnswerAsTheWholeMap(string name, float minX, float minZ, float maxX, float maxZ,
        MapSceneChannels channels)
    {
        string fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "window-oracle", name + ".json");
        string saved = File.ReadAllText(fixture);
        if (name != "rim-ground")
            Assert.Equal(saved, MapDocumentFile.SaveText(MapWindowOracleFixtures.Build(name)));
        var loaded = MapDocumentFile.LoadText(saved);
        Assert.Empty(MapDocumentValidator.Validate(loaded, MapDocRegistry.CreateDefault()));
        _ = MapDocumentFile.SaveText(loaded);
        var (_, _, shore) = MapScenesBuilder.Build("shore");
        var assetSource = name == "paint-gap" ? new MapDirectoryAssetSource(Path.GetDirectoryName(fixture)!) : shore;
        var assets = MapAssetClosure.Load(loaded.NativeAssets, assetSource);
        using var stored = MapDocumentSource.FromDocument(loaded);
        var source = MapScenesWindow.Open(stored, assets);
        var scope = MapScenesWindow.Create(minX, minZ, maxX, maxZ) with { Channels = channels };
        if (name == "paint-gap") scope = scope with { DrawBounds = new(-2, -64, -8, 268, 64, 1) };
        var full = MapPrefabResolver.Expand(loaded, assets, new(), null, MapDocumentSurfaceSource.Capture(loaded), WholeQuery);
        var expected = full.Acquire(scope.Surfaces with { Limits = WholeQuery });
        Assert.Equal(MapAcquireStatus.Complete, expected.Status);
        var actual = source.Acquire(scope);
        Assert.True(actual.Scene is not null,
            FormattableString.Invariant($"{name} ({minX:R},{minZ:R})-({maxX:R},{maxZ:R}) {actual.Status} {actual.Capacity}"));
        var given = actual.Scene!;
        if (channels.HasFlag(MapSceneChannels.Terrain))
            Assert.Equal(Terrain(expected), Terrain(given.SurfaceView));
        Assert.Equal(expected.Witness.Records.Select(r => (r.Id, r.Anchor)), given.SurfaceView.Witness.Records.Select(r => (r.Id, r.Anchor)));
        if (channels.HasFlag(MapSceneChannels.Placements))
        {
            bool Draws(MapResolvedPlacement p) => p.Transform.Position.X >= minX && p.Transform.Position.X <= maxX &&
                p.Transform.Position.Z >= minZ && p.Transform.Position.Z <= maxZ;
            var visible = full.Placements.Where(Draws).Select(p => (p.PlacementId, p.Transform)).ToArray();
            Assert.Equal(visible, given.Placements.Where(Draws).Select(p => (p.PlacementId, p.Transform)));
            var visibleIds = visible.Select(p => p.PlacementId).ToHashSet(StringComparer.Ordinal);
            ComparePoints(given, full, expected, visibleIds);
        }
        else
        {
            ComparePoints(given, full, expected, new HashSet<string>(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void AFarMaskKeepsItsPoseWhenAnotherRecordBringsItsPatch()
    {
        string fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "window-oracle", "far-mask.json");
        string text = File.ReadAllText(fixture);
        Assert.Equal(text, MapDocumentFile.SaveText(MapWindowOracleFixtures.Build("far-mask")));
        var map = MapDocumentFile.LoadText(text);
        Assert.Empty(MapDocumentValidator.Validate(map, MapDocRegistry.CreateDefault()));
        var (_, assets, _) = MapScenesBuilder.Build("shore");
        using var stored = MapDocumentSource.FromDocument(map);
        var whole = WholePlants(map, assets, "bank");
        var window = MapScenesWindow.Create(-.25f, -.25f, 1.25f, 1.25f) with { Channels = MapSceneChannels.Foliage };
        Assert.Contains(whole, plant => plant.Position.X is >= 0f and <= 1f && plant.Position.Z is >= 0f and <= 1f);
        Assert.Equal(whole, ScopedPlants(MapScenesWindow.Open(stored, assets), window, "bank"));
    }

    [Fact]
    public void TwoWindowsAgreeOnPlantsInAChunkThatCrossesThePaintedBoundary()
    {
        string fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "window-oracle", "paint-plant-gap.json");
        string text = File.ReadAllText(fixture);
        Assert.Equal(text, MapDocumentFile.SaveText(MapWindowOracleFixtures.Build("paint-plant-gap")));
        var map = MapDocumentFile.LoadText(text);
        Assert.Empty(MapDocumentValidator.Validate(map, MapDocRegistry.CreateDefault()));
        var assets = MapAssetClosure.Load(map.NativeAssets, new MapDirectoryAssetSource(Path.GetDirectoryName(fixture)!));
        using var stored = MapDocumentSource.FromDocument(map);
        var source = MapScenesWindow.Open(stored, assets);
        var left = MapScenesWindow.Create(-9.5f, -7, .5f, 3) with { Channels = MapSceneChannels.Foliage };
        var right = MapScenesWindow.Create(.5f, -7, 6, 3) with { Channels = MapSceneChannels.Foliage };
        var whole = WholePlants(map, assets, "paint-bank");
        Assert.Contains(whole, plant => plant.Position.X <= .5f);
        Assert.Contains(whole, plant => plant.Position.X > .5f);
        Assert.Equal(whole, ScopedPlants(source, left, "paint-bank"));
        Assert.Equal(whole, ScopedPlants(source, right, "paint-bank"));
    }

    static GroundCoverInstance[] WholePlants(MapDocument map, MapAssetClosure assets, string layer)
    {
        var capture = MapFoliageGenerationContext.Capture(map, assets, null, WholeQuery);
        Assert.Equal(MapFoliageStatus.Complete, capture.Status);
        return Plants(MapFoliageDistribution.GenerateInstances(capture.Context!, layer, new(0, 0), new()));
    }

    static GroundCoverInstance[] ScopedPlants(MapSceneSource source, MapSceneScope scope, string layer)
    {
        var capture = MapFoliageGenerationContext.CaptureWindow(source, scope);
        Assert.Equal(MapFoliageStatus.Complete, capture.Status);
        return Plants(MapFoliageDistribution.GenerateInstances(capture.Context!, layer, new(0, 0), new()));
    }

    static GroundCoverInstance[] Plants(MapFoliageInstanceBatch batch)
    {
        Assert.Equal(MapFoliageStatus.Complete, batch.Status);
        return Enumerable.Range(0, batch.Count).Select(i => batch.Columns[i]).ToArray();
    }

    internal static (MapFaceKey Key, MapExactTriangle Triangle)[] Terrain(MapScopedSurfaces view)
    {
        var rows = new List<(MapFaceKey, MapExactTriangle)>();
        var surfaces = view.Surfaces.ToDictionary(row => row.Id, StringComparer.Ordinal);
        foreach (var patch in view.Witness.Present)
        {
            if (view.Meets(patch.Key) && surfaces[patch.Key.SurfaceId].Role != MapSurfaceRole.PaintOverride)
            {
                var ground = MapEffectiveGeometry.Patch(view, patch.Key);
                foreach (var face in ground.Faces)
                    rows.Add((face.Key, ground.ExactTriangle(face)));
            }
            foreach (var wall in view.RecordsIn(patch.Key).OfType<MapWallStrip>())
            {
                MapChainResolution Chain(MapRecordRef reference)
                {
                    Assert.True(view.TryRecord(reference, out var record, out _));
                    return MapBoundaryGeometry.ResolveChain(Assert.IsType<MapBoundaryChain>(record), view);
                }
                var strip = MapWallStripCompiler.Compile(wall, Chain(wall.LowerChain), Chain(wall.UpperChain));
                foreach (var face in strip.Faces)
                    rows.Add((face.Key, new(strip.ExactVertices[face.A], strip.ExactVertices[face.B], strip.ExactVertices[face.C])));
            }
        }
        return rows.OrderBy(row => row.Item1).ToArray();
    }

    static void ComparePoints(MapScopedScene given, MapEffectiveResources full, MapScopedSurfaces expected,
        HashSet<string> visibleIds)
    {
        var scope = given.Scope.Surfaces;
        var narrow = new MapSpaceMembership(given.SurfaceView);
        var whole = new MapSpaceMembership(expected);
        foreach (float x in Axis(scope.LocalMin.X, scope.LocalMax.X))
            foreach (float z in Axis(scope.LocalMin.Y, scope.LocalMax.Y))
                foreach (float y in new[] { -1f, 1f, 2f, 4f, 8f })
                {
                    var point = new MapFramePoint(scope.Frame, new(x, y, z));
                    var left = narrow.Query(point);
                    var right = whole.Query(point);
                    Assert.True(left.Status == right.Status && left.SpaceId == right.SpaceId,
                        FormattableString.Invariant($"room at {x:R},{y:R},{z:R} narrow={left.Status}:{left.SpaceId} whole={right.Status}:{right.SpaceId}"));
                    if (visibleIds.Count == 0) continue;
                    var actualRoofs = MapRoofPolicy.Evaluate(given, point, MapRoofMode.Auto);
                    var wholeRoofs = MapRoofPolicy.Evaluate(full, expected, point, MapRoofMode.Auto);
                    Assert.Equal(wholeRoofs.Roofs.Where(r => visibleIds.Contains(r.RoofPlacementId)),
                        actualRoofs.Roofs.Where(r => visibleIds.Contains(r.RoofPlacementId)));
                }
    }

    static float[] Axis(float low, float high) =>
        [low, MathF.BitIncrement(low), (low + high) / 2, MathF.BitDecrement(high), high];
}
