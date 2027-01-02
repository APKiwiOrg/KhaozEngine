using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Storage;

public sealed class MapStandalonePaintSearchTests
{
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "paint-search");

    [Theory]
    [InlineData("soft-paint-floor-025.json", 1.2f, true)]
    [InlineData("soft-paint-floor-100.json", 1.2f, true)]
    [InlineData("soft-paint-floor-025.json", 0f, false)]
    public void AWindow_FindsStandalonePaintInThePaintedFloorCell(string file, float maxX, bool found)
    {
        var document = MapDocumentFile.Load(Path.Combine(Fixtures, file));
        var source = Source(document);
        var result = source.FindPatches(new MapSurfaceScope(WorldFrame.Origin, new(-9.5f, -7), new(maxX, 3),
            null, null, [MapSurfaceRole.SupportFloor, MapSurfaceRole.PaintOverride], null, new(MaxPageReads: 128)));
        Assert.Equal(MapFindStatus.Complete, result.Status);
        if (found)
            Assert.Contains(result.Patches, patch => patch.Key.SurfaceId == "a/paint");
        else
            Assert.DoesNotContain(result.Patches, patch => patch.Key.SurfaceId == "a/paint");
    }

    [Theory]
    [InlineData("painter", 0.75f, 1f, 1.15, true)]
    [InlineData("painter", 0.75f, 1f, 1.5, false)]
    [InlineData("coarse-painter", 10.25f, 10.5f, 1.15, true)]
    public void AWindow_FindsPaintFarEnoughForSoftOutlines(string id, float minX, float maxX, double paintX, bool found)
    {
        var document = MapDocumentFile.Load(Path.Combine(Fixtures, "fine-paint-fade.json"));
        document.NativeResourceTransforms = document.NativeResourceTransforms!.Select(t => t.OwnerId == "painter"
            ? t with { Transform = t.Transform with { X = paintX } } : t).ToArray();
        var result = Source(document).FindPatches(new MapSurfaceScope(WorldFrame.Origin, new(minX, -0.75f),
            new(maxX, -0.25f), null, null, [MapSurfaceRole.SupportFloor, MapSurfaceRole.PaintOverride],
            null, new(MaxPageReads: 128)));
        Assert.Equal(MapFindStatus.Complete, result.Status);
        if (found)
            Assert.Contains(result.Patches, patch => patch.Key.SurfaceId == id);
        else
            Assert.DoesNotContain(result.Patches, patch => patch.Key.SurfaceId == id);
    }

    [Theory]
    [InlineData(.75f, 1f, false)]
    [InlineData(1.0625f, 1.125f, true)]
    public void AScaledPainter_ContributesRecordsOnlyInItsOrdinarySearch(float minX, float maxX, bool ordinary)
    {
        var document = MapDocumentFile.Load(Path.Combine(Fixtures, "fine-paint-fade.json"));
        document.NativeResourceTransforms = document.NativeResourceTransforms!.Select(t =>
            t with { Transform = t.Transform with { Scale = .5 } }).ToArray();
        var paint = document.Surfaces.Patches[new("painter", 0, 0)];
        var room = new MapSpaceDoc("paint-anchor", MapSpaceKind.Exterior, null, null, [], [], [], []);
        paint.Records.Add(room);

        var scope = new MapSurfaceScope(WorldFrame.Origin, new(minX, -.375f), new(maxX, -.125f),
            null, null, [MapSurfaceRole.SupportFloor, MapSurfaceRole.PaintOverride], null, new(MaxPageReads: 128));
        var view = MapScopedSurfaces.Acquire(Source(document), scope, []);
        Assert.Equal(MapAcquireStatus.Complete, view.Status);
        Assert.Contains(view.Witness.Present, row => row.Key == paint.Key);
        Assert.Equal(ordinary, view.Witness.Records.Contains(new MapRecordRef(room.Id, paint.Key)));
    }

    [Fact]
    public void ATileWindow_LoadsTheFinePainterNeededAtItsEdge()
    {
        var document = MapDocumentFile.Load(Path.Combine(Fixtures, "fine-paint-fade.json"));
        var ground = document.Surfaces.Patches[new("ground", 1, 0)].Clone();
        ground.CellMinX = 48;
        var paint = document.Surfaces.Patches[new("painter", 0, 0)].Clone();
        paint.Key = new("painter", 2, 0);
        paint.CellMinX = 2;
        document.Surfaces.Patches.Clear();
        document.Surfaces.Patches.Add(ground.Key, ground);
        document.Surfaces.Patches.Add(paint.Key, paint);
        document.Surfaces.Refs.RemoveAll(surface => surface.Id == "coarse-painter");
        document.NativeResourceTransforms = [];

        string directory = SurfaceStorageFixtures.SaveToTemp(document);
        try
        {
            var loaded = MapDocumentFile.LoadTiled(directory, new MapTileRect(new(0, -1), new(0, -1)));
            var result = MapDocumentSurfaceSource.Capture(loaded).FindPatches(new MapSurfaceScope(
                WorldFrame.Origin, new(15.75f, -0.75f), new(16, -0.25f), null, null,
                [MapSurfaceRole.SupportFloor, MapSurfaceRole.PaintOverride], null, new(MaxPageReads: 128)));
            Assert.Equal(MapFindStatus.Complete, result.Status);
            Assert.Contains(result.Patches, patch => patch.Key == paint.Key);
        }
        finally { Directory.Delete(directory, true); }
    }

    static IMapSurfaceSource Source(MapDocument document)
    {
        var transforms = (document.NativeResourceTransforms ?? []).ToDictionary(
            t => MapEffectiveContext.Key(t.Kind, t.OwnerId), t => t.Transform, StringComparer.Ordinal);
        var context = new MapEffectiveContext(document.Surfaces, transforms, new string('a', 64));
        return new MapComposedSurfaceSource(context, MapDocumentSurfaceSource.Capture(document));
    }

    public static IEnumerable<object[]> MovedWindows()
    {
        foreach (string line in File.ReadLines(Path.Combine(Fixtures, "moved-paint-windows.tsv")))
        {
            string[] columns = line.Split('\t');
            string[] label = columns[0].Split('-');
            yield return [label[0] + "-paint", float.Parse(columns[1], CultureInfo.InvariantCulture),
                float.Parse(columns[2], CultureInfo.InvariantCulture), label[1] == "moved"];
        }
    }

    [Theory]
    [MemberData(nameof(MovedWindows))]
    public void AWindow_FindsUnposedPaintAtThePaintedFloorPose(string id, float x, float z, bool found)
    {
        var document = MapDocumentFile.Load(Path.Combine(Fixtures, "paint-on-moved-floor.json"));
        var assets = MapAssetClosure.Load(document.NativeAssets, new MapDirectoryAssetSource(Fixtures));
        var source = MapPrefabResolver.Expand(document, assets, new(), null, MapDocumentSurfaceSource.Capture(document));
        var result = source.Acquire(new MapSurfaceScope(WorldFrame.Origin, new(x - 0.125f, z - 0.125f),
            new(x + 0.125f, z + 0.125f), null, null,
            [MapSurfaceRole.SupportFloor, MapSurfaceRole.PaintOverride], null, new(MaxPageReads: 128)));
        Assert.Equal(MapAcquireStatus.Complete, result.Status);
        if (found)
            Assert.Contains(result.Witness.Present, patch => patch.Key.SurfaceId == id);
        else
            Assert.DoesNotContain(result.Witness.Present, patch => patch.Key.SurfaceId == id);
    }
}
