using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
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

    [Fact]
    public void AnOutsideBuilding_ContributesItsPaintWithNoRoomWallOrFloor()
    {
        var fixture = PrefabFixtures.WithOutsidePaint();
        var window = Open(fixture.Document, fixture.Assets, 0, -2, 1.2f, -.5f);
        var whole = Open(fixture.Document, fixture.Assets, 0, -16, 16, 0);
        Assert.Contains(window.Surfaces.Patches.Keys, key => key.SurfaceId == "a/paint");
        Assert.DoesNotContain(window.Surfaces.Patches.Keys, key => key.SurfaceId is "a/floor" or "a/ceiling");
        Assert.DoesNotContain(window.SurfaceView.Witness.Records, record => record.Id.StartsWith("a/", StringComparison.Ordinal));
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
