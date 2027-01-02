using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Support;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Foliage;
using KhaozEngine.Tests.MapDoc.Prefabs;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Scene;

public sealed class MapScenePaintSearchTests
{
    [Theory]
    [InlineData("soft-paint-floor-025.json", "a/paint", -9.5f, -7, 1.2f, 3, true)]
    [InlineData("soft-paint-floor-025.json", "a/paint", -9.5f, -7, 0, 3, false)]
    [InlineData("fine-paint-fade.json", "painter", .75f, -.75f, 1, -.25f, true)]
    [InlineData("fine-paint-fade.json", "coarse-painter", 10.25f, -.75f, 10.5f, -.25f, true)]
    public void SceneWindow_HoldsOnlyPaintersInTheTargetFloorReach(string file, string paint, float minX, float minZ,
        float maxX, float maxZ, bool found)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "paint-search", file);
        var document = MapDocumentFile.Load(path);
        document.NativeAssets.Clear();
        document.Placements.Clear();
        document.Prefabs = null;
        document.BuildingIntent = null;
        document.Water = null;
        document.NativeResourceTransforms = document.NativeResourceTransforms?.Where(t => t.Kind == MapPrefabChildKind.Surface).ToArray();
        var assets = MapAssetClosure.Load([], new MapDirectoryAssetSource(Path.GetDirectoryName(path)!));
        var acquired = Open(document, assets, minX, minZ, maxX, maxZ);
        Assert.Equal(found, acquired.Surfaces.Patches.Keys.Any(key => key.SurfaceId == paint));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOutsideBuilding_ContributesItsPaintWithNoRoomWallOrFloor(bool replaced)
    {
        var fixture = PrefabFixtures.WithOutsidePaint();
        if (replaced)
        {
            var definition = (MapPrefabSurfaceChild)fixture.Assets.GetPrefab("hut").Children.Single(child => child.Key.Key == "paint");
            var patch = definition.Patches.Single();
            Array.Fill(patch.Cells, patch.Cells[0] with { Underlay = 9 });
            var instance = fixture.Document.Prefabs!.Instances.Single() with
            {
                Overrides = [new MapPrefabReplaceOverride(definition.Key, definition)],
            };
            fixture.Document.Prefabs = new(1, 1, [instance], []);
        }
        var window = Open(fixture.Document, fixture.Assets, 0, -2, 1.2f, -.5f);
        var whole = Open(fixture.Document, fixture.Assets, 0, -16, 16, 0);
        var paint = window.Surfaces.Patches[new("a/paint", 0, 0)];
        Assert.Equal((ushort)(replaced ? 9 : 7), paint.Cells[0].Underlay);
        Assert.DoesNotContain(window.Surfaces.Patches.Keys, key => key.SurfaceId is "a/floor" or "a/ceiling");
        Assert.DoesNotContain(window.SurfaceView.Witness.Records, record => record.Id.StartsWith("a/", StringComparison.Ordinal));
        var smaller = window.Product.Acquire(window.Scope.Surfaces with { LocalMin = new(1, -1.5f), LocalMax = new(1.2f, -.75f) });
        Assert.Equal(MapAcquireStatus.Complete, smaller.Status);
        Assert.Contains(smaller.Witness.Present, row => row.Key == paint.Key);
        Assert.Contains(whole.SurfaceView.Witness.Records, record => record.Id == "a/room");
        Assert.Contains(whole.SurfaceView.Witness.Records, record => record.Id == "a/wall");
    }

    [Fact]
    public void AModelFloor_FindsFinePaintWithoutANativeMetreFloor()
    {
        var fixture = PrefabFixtures.RoomFreeSupportResource();
        var document = fixture.Document;
        document.Prefabs = new(1, 1, [document.Prefabs!.Instances.Single() with { ParentSpace = null }], []);
        document.Surfaces.Refs.Clear();
        document.Surfaces.Patches.Clear();
        var surface = PrefabFixtures.Surface("painter", MapSurfaceRole.PaintOverride) with
        {
            Frame = MapLatticeFrame.ImportedMetreCentimetre with { CellUnitMetres = new(1, 4) },
            PaintTargetSurfaceId = PrefabFixtures.SupportFloorId,
        };
        var paint = PrefabFixtures.Patch(surface.Id, 4, 4, 0);
        paint.CellMinX = 7;
        Array.Fill(paint.Cells, new(7, 0, MapOverlayCut.Full, 0, MapCellFlags.None, MapCellTopology.Auto));
        document.Surfaces.Refs.Add(surface);
        document.Surfaces.Patches.Add(paint.Key, paint);
        var window = Open(document, fixture.Assets, .5f, -.75f, 1.2f, -.25f);
        Assert.Contains(window.Surfaces.Patches.Keys, key => key.SurfaceId == PrefabFixtures.SupportFloorId);
        Assert.Contains(paint.Key, window.Surfaces.Patches.Keys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FloorOnlyScene_UsesThePaintRequestedByItsSeat(bool foliage)
    {
        const string movedId = "translated-floor";
        const string painter = "translated-paint";
        var point = new MapExactPoint(new(1107, 8), default, new(85, 8));
        float x = point.X.ToSingle(), z = point.Z.ToSingle();
        string rootPath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "paint-search");
        var document = MapDocumentFile.Load(Path.Combine(rootPath, "paint-on-moved-floor.json"));
        var assets = foliage ? MapAssetClosure.Load([], new MapDirectoryAssetSource(rootPath)) : PrefabFixtures.Create().Assets;
        document.NativeAssets = assets.Roots.ToList();
        if (!foliage)
            document.Placements.Add(new MapPlacement
            {
                Id = "paint-seat", Kind = "item", AssetId = "item", X = x, Z = z,
                Y = null, Scale = 1, NumericId = ++document.NumericIdHighWaterMark,
                SupportBinding = new(MapSupportBindingKind.Surface, movedId, null, null, null, null),
            });

        using var stored = MapDocumentSource.FromDocument(document);
        var capture = MapSceneSource.Capture(stored, assets);
        var source = Assert.IsType<MapSceneSource>(capture.Source);
        var limits = new MapQueryLimits(MaxPageReads: 128);
        var seat = foliage ? MapFoliageOwners.SeatScope(point, limits) : MapResolverV2.SeatScope(point, limits);
        var mainWindow = foliage
            ? new MapSurfaceScope(WorldFrame.Origin, new(x - .25f, z - .25f), new(x + .25f, z + .25f),
                null, null, seat.Roles, null, limits)
            : seat;
        var main = new MapSceneScope(mainWindow with { Roles = [MapSurfaceRole.SupportFloor] },
            new(x - 2, -32, z - 2, x + 2, 32, z + 2), foliage ? 0 : MapSceneChannels.Placements);
        var result = foliage
            ? MapSceneAcquisition.Run(source, main, new(source.Data.Limits),
                new([], new HashSet<MapSceneResourceKey>(), [seat]))
            : source.Acquire(main);
        Assert.True(result.Status == MapSceneStatus.CompleteForScope, $"{result.Status}: {string.Join('|', result.Findings)}");
        var scene = Assert.IsType<MapScopedScene>(result.Scene);
        Assert.DoesNotContain(scene.SurfaceView.Witness.Present, row => row.Key.SurfaceId == painter);
        var view = scene.Product.Acquire(seat);
        Assert.Equal(MapAcquireStatus.Complete, view.Status);
        Assert.Contains(view.Witness.Present, row => row.Key.SurfaceId == painter);
        if (!foliage) return;

        var face = new MapSupportQuery(view).SampleSurfaceExact(point, movedId).Face!.Value;
        var floor = view.Surfaces.Single(surface => surface.Id == movedId);
        var ground = view.Patch(new(movedId, 0, 0)).Patch!;
        var patch = MapSurfaceCompiler.Compile(floor, ground);
        patch = MapFoliageMaterials.ApplyWorldPaint(view, patch, MapFoliageMaterials.WorldPaint(view, movedId));
        var coverage = patch.Paint.Single(paint => paint.Face == face);
        var layer = FoliageFixtures.Layer("paint-seat", new(MapSupportBindingKind.Surface, movedId, null, null, null, null),
            x - .125f, z - .125f, .25f, 1, 1, [255], [3]);
        var material = new MapFoliageMaterials(layer, scene.PaintRegions);
        coverage = material.Coverage(face, coverage, new(point.X, point.Z));
        var reason = material.Reason(coverage, MapCellFlags.None, out ushort visible);
        Assert.Equal(MapFoliageReason.Accepted, reason);
        Assert.Equal((ushort)3, visible);
    }

    [Fact]
    public void AContainedPaintSeat_ReusesTheMainGroundReads()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "paint-search");
        var document = MapDocumentFile.Load(Path.Combine(root, "paint-on-moved-floor.json"));
        document.NativeAssets.Clear();
        var assets = MapAssetClosure.Load([], new MapDirectoryAssetSource(root));
        using var stored = MapDocumentSource.FromDocument(document);
        var source = Assert.IsType<MapSceneSource>(MapSceneSource.Capture(stored, assets).Source);
        const float x = 138.375f, z = 10.625f;
        var limits = new MapQueryLimits(MaxPageReads: 128);
        var seat = new MapSurfaceScope(WorldFrame.Origin, new(x, z), new(x, z),
            null, null, Enum.GetValues<MapSurfaceRole>(), null, limits);
        var main = new MapSceneScope(seat with
        {
            LocalMin = new(x - .25f, z - .25f),
            LocalMax = new(x + .25f, z + .25f),
            Roles = [MapSurfaceRole.SupportFloor],
        }, new(x - .25f, -32, z - .25f, x + .25f, 32, z + .25f), MapSceneChannels.Terrain);

        var control = Read([]);
        var withSeat = Read([seat]);
        var ground = control.Callers[MapAcquisitionCaller.NativeKey];
        var groundWithSeat = withSeat.Callers[MapAcquisitionCaller.NativeKey];
        Assert.True(ground.Scopes > 0);
        Assert.Equal(ground.Scopes, groundWithSeat.Scopes);
        Assert.Equal(ground.Keys, groundWithSeat.Keys);
        Assert.Equal(1, control.GroundWindows);
        Assert.Equal(control.GroundWindows, withSeat.GroundWindows);

        MapAcquisitionDiagnostics Read(MapSurfaceScope[] seats)
        {
            var admission = new MapSceneAdmission(source.Data.Limits);
            var observed = admission.ObserveAcquisition();
            var result = MapSceneAcquisition.Run(source, main, admission, new([], new HashSet<MapSceneResourceKey>(), seats));
            Assert.Equal(MapSceneStatus.CompleteForScope, result.Status);
            return observed;
        }
    }

    [Fact]
    public void AWindowBesidePaintWithoutItsFloor_StaysEmpty()
    {
        var fixture = PrefabFixtures.WithOutsidePaint();
        fixture.Document.Surfaces.Patches.Clear();
        var window = Open(fixture.Document, fixture.Assets, 0, -2, 1.2f, -.5f);
        Assert.Empty(window.Surfaces.Patches);
    }

    [Fact]
    public void PaintPatchAdmission_PrecedesItsTargetAllowance()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "paint-search");
        var document = MapDocumentFile.Load(Path.Combine(root, "fine-paint-fade.json"));
        using var stored = MapDocumentSource.FromDocument(document);
        var captured = MapSceneSource.Capture(stored, MapAssetClosure.Load([], new MapDirectoryAssetSource(root)));
        var source = Assert.IsType<MapSceneSource>(captured.Source);
        var scope = new MapSurfaceScope(WorldFrame.Origin, new(.75f, -.75f), new(1, -.25f), null, null,
            Enum.GetValues<MapSurfaceRole>(), null, new(MaxPageReads: 128));
        var windows = new MapSceneWindows(source.Data, placed: false);
        windows.Open(scope);
        var input = MapEffectiveResolutionInput.FromDocument(document) with { Surfaces = new() };
        var ground = document.Surfaces.Patches[new("ground", 0, 0)];
        input.Surfaces.Patches.Add(ground.Key, ground);
        var admission = new MapSceneAdmission(new(MaxSelectedResources: 0), foliageLimits: new MapFoliageContextLimits(MaxPaintTargets: 0));
        var refusal = Assert.Throws<MapSceneCapacityException>(() => source.Data.Paint.Bring(source.Data, input, windows, scope,
            new HashSet<string>(), new HashSet<string> { "ground" }, admission));
        Assert.Equal(new MapSceneCapacity("MaxSelectedResources", 1, 0), refusal.Capacity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndexedPaint_MatchesAnExhaustiveWindowSearch(bool turned)
    {
        var random = new Random(2601);
        var painter = PrefabFixtures.Surface("painter", MapSurfaceRole.PaintOverride);
        var floor = PrefabFixtures.Surface("ground", MapSurfaceRole.SupportFloor);
        var units = new MapRational[] { new(1, 8), new(1, 4), new(1, 2), new(1, 1), new(2, 1), new(4, 1) };
        var patches = new List<(MapSceneResourceKey Key, MapCellRect Cells, MapSurfaceRef Painter, MapSurfaceRef Target,
            MapEffectiveTransform? PaintPose, MapEffectiveTransform? TargetPose, MapScenePaintBounds Bounds)>();
        Add(new(0, 0, 8, 8), painter with { Frame = painter.Frame with { CellUnitMetres = units[0] } },
            floor with { Frame = floor.Frame with { CellUnitMetres = units[0] } }, new(1.15, 0, 0, 0, 1), null);
        for (int i = 0; i < 48; i++)
        {
            int x = random.Next(-6, 6), z = random.Next(-6, 6);
            Add(new(x, z, x + random.Next(1, 5), z + random.Next(1, 5)),
                painter with { Frame = painter.Frame with { CellUnitMetres = units[i % units.Length] } },
                floor with { Frame = floor.Frame with { CellUnitMetres = units[(i + 3) % units.Length] } },
                i % 3 == 0 ? null : Pose(), i % 4 == 0 ? null : Pose());
        }
        var rows = patches.ToDictionary(row => row.Key);
        MapBox3? Bounds(MapSceneResourceKey key) => rows[key].Bounds.Box;
        var index = new MapSceneSpatialIndex(patches.Select(row => new MapSceneResourceMetadata(row.Key, default,
            MapSceneResourceBounds.Rectangle(row.Cells, row.Painter.Frame, row.PaintPose ?? new(0, 0, 0, 0, 1)), "")).ToArray(), Bounds);
        int hitCount = Compare(.75f, -.75f, 1, -.25f);
        Assert.True(hitCount > 0);
        for (int i = 0; i < 24; i++)
        {
            float x = random.Next(-30, 30) + .25f, z = random.Next(-30, 30) + .125f;
            hitCount += Compare(x, z, x + random.Next(1, 35), z + random.Next(1, 35));
        }
        Assert.True(hitCount > 5);

        MapEffectiveTransform Pose() => new(random.Next(-32, 32) + .125, 0, random.Next(-32, 32) + .25,
            turned ? random.Next(-4, 5) * .2375 : 0, Math.ScaleB(1, random.Next(-2, 3)));
        void Add(MapCellRect cells, MapSurfaceRef paint, MapSurfaceRef target, MapEffectiveTransform? paintPose, MapEffectiveTransform? targetPose) =>
            patches.Add((new("Patch", $"{patches.Count:D3}"), cells, paint, target, paintPose, targetPose,
                MapScenePaintBounds.Around(cells, paint, target, paintPose, targetPose)));
        int Compare(float minX, float minZ, float maxX, float maxZ)
        {
            MapExactRect window = new(MapExactValue.FromSingle(minX), MapExactValue.FromSingle(minZ),
                MapExactValue.FromSingle(maxX), MapExactValue.FromSingle(maxZ));
            bool Matches(MapSceneResourceKey key)
            {
                var row = rows[key];
                return MapPaintSearch.Cells(window, row.Painter, row.Target, row.PaintPose, row.TargetPose).Overlaps(row.Cells);
            }
            var expected = patches.Select(p => p.Key).Where(Matches).ToArray();
            var search = MapScenePaintBounds.Query(window, turned);
            Assert.Equal(expected, index.Query(search, out _, candidateBounds: Bounds).Where(Matches));
            return expected.Length;
        }
    }

    static MapScopedScene Open(MapDocument document, MapAssetClosure assets, float minX, float minZ, float maxX, float maxZ)
    {
        using var stored = MapDocumentSource.FromDocument(document);
        var capture = MapSceneSource.Capture(stored, assets);
        Assert.True(capture.Source is not null, string.Join('\n', capture.Findings));
        var scope = new MapSceneScope(new(WorldFrame.Origin, new(minX, minZ), new(maxX, maxZ), null, null,
            Enum.GetValues<MapSurfaceRole>(), null, new(MaxPageReads: 128)), new(minX, -100, minZ, maxX, 100, maxZ), MapSceneChannels.All);
        var acquired = capture.Source.Acquire(scope);
        Assert.True(acquired.Witness.CompleteForScope, string.Join('\n', acquired.Findings));
        return Assert.IsType<MapScopedScene>(acquired.Scene);
    }
}
