using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWindowOracleSolidTests(ITestOutputHelper output)
{
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "window-oracle");
    static readonly string Solid = Path.Combine(Fixtures, "solid");

    public static IEnumerable<object[]> Windows(bool unreadWalls)
    {
        foreach (string line in File.ReadLines(Path.Combine(Solid, "windows.tsv")))
        {
            string[] fields = line.Split('\t');
            if ((fields[0] == "unread-wall") == unreadWalls)
                yield return [fields[0], fields[1], fields[2], string.Join(" ", fields[3..7]), fields[9]];
        }
    }

    [Theory]
    [MemberData(nameof(Windows), false)]
    public void ItAcquiresTheAuthoredRecordsInTheWindow(string group, string file, string layout, string bounds,
        string expectedIds) => AssertAuthoredRecords(group, file, layout, bounds, expectedIds);

    [UnreadWallsTheory]
    [Trait("Category", "Diagnostic")]
    [Trait("Issue", "2585")]
    [MemberData(nameof(Windows), true)]
    public void ItAcquiresUnreadWallsInTheWindow(string group, string file, string layout, string bounds,
        string expectedIds) => AssertAuthoredRecords(group, file, layout, bounds, expectedIds);

    void AssertAuthoredRecords(string group, string file, string layout, string bounds,
        string expectedIds)
    {
        float[] coordinates = bounds.Split(' ').Select(value => float.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        string assetDirectory = layout == "ledge"
            ? Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "maps", "ledge")
            : Fixtures;
        var document = MapDocumentFile.Load(Path.Combine(Solid, file));
        var assets = MapAssetClosure.Load(document.NativeAssets, new MapDirectoryAssetSource(assetDirectory));
        using var stored = MapDocumentSource.FromDocument(document);
        var scope = MapScenesWindow.Create(coordinates[0], coordinates[1], coordinates[2], coordinates[3]);
        scope = scope with { Surfaces = scope.Surfaces with { Limits = new(MaxPageReads: 128) } };
        var actual = MapScenesWindow.Open(stored, assets).Acquire(scope);
        var full = MapPrefabResolver.Expand(document, assets, new(), null, MapDocumentSurfaceSource.Capture(document),
            MapWindowOracleTests.WholeQuery);
        var whole = full.Acquire(scope.Surfaces with { Limits = MapWindowOracleTests.WholeQuery });
        output.WriteLine($"{group} {file} narrow={actual.Status} whole={whole.Status} reads={actual.Work.PayloadReads}");
        Assert.Equal(MapSceneStatus.CompleteForScope, actual.Status);
        Assert.Equal(MapAcquireStatus.Complete, whole.Status);
        var scene = Assert.IsType<MapScopedScene>(actual.Scene);
        string[] ids = expectedIds.Split(',');
        var actualRecords = Records(scene.SurfaceView, ids);
        var wholeRecords = Records(whole, ids);
        var actualMissing = ids.Except(actualRecords.Select(row => row.Id), StringComparer.Ordinal).ToArray();
        var wholeMissing = ids.Except(wholeRecords.Select(row => row.Id), StringComparer.Ordinal).ToArray();
        var actualTerrain = MapWindowOracleTests.Terrain(scene.SurfaceView).Where(row => ids.Contains(row.Key.OwnerId, StringComparer.Ordinal)).ToArray();
        var wholeTerrain = MapWindowOracleTests.Terrain(whole).Where(row => ids.Contains(row.Key.OwnerId, StringComparer.Ordinal)).ToArray();
        output.WriteLine($"narrow missing={string.Join(',', actualMissing)} wall faces={actualTerrain.Length}");
        output.WriteLine($"whole missing={string.Join(',', wholeMissing)} wall faces={wholeTerrain.Length}");
        Assert.True(actualMissing.Length == 0 && wholeMissing.Length == 0,
            $"narrow missing {string.Join(',', actualMissing)}. Whole missing {string.Join(',', wholeMissing)}.");
        Assert.Equal(wholeRecords, actualRecords);
        Assert.NotEmpty(actualTerrain);
        Assert.Equal(wholeTerrain, actualTerrain);
    }

    static (string Id, MapPatchKey Anchor)[] Records(MapScopedSurfaces view, string[] ids) =>
        view.Witness.Records.Where(row => ids.Contains(row.Id, StringComparer.Ordinal))
            .OrderBy(row => row.Id, StringComparer.Ordinal).Select(row => (row.Id, row.Anchor)).ToArray();
}

sealed class UnreadWallsTheoryAttribute : TheoryAttribute
{
    public UnreadWallsTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("KE_MAP_WINDOW_ORACLE_UNREAD_WALLS") != "1")
            Skip = "Set KE_MAP_WINDOW_ORACLE_UNREAD_WALLS=1 to run the format 9 wall cases for #2585.";
    }
}
