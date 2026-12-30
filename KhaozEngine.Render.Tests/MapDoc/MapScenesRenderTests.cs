using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Render.MapDoc;

public sealed class MapScenesRenderTests(ITestOutputHelper output)
{
    [NativeFact]
    public void HeadlessRenderProductsMatchTheRecordedOracle()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "maps");
        string? print = Environment.GetEnvironmentVariable("KE_MAP_SCENES_RENDER_PRINT");
        string? renew = Environment.GetEnvironmentVariable("KE_MAP_SCENES_RENDER_RENEW");
        var actual = new List<string>();
        foreach (string folder in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            string whole = Path.Combine(folder, "whole.json");
            if (!File.Exists(whole)) continue;
            string map = Path.GetFileName(folder);
            MapDocument document = MapDocumentFile.Load(whole);
            MapAssetClosure assets = MapAssetClosure.Load(document.NativeAssets, new MapDirectoryAssetSource(folder));
            using var memory = MapDocumentSource.FromDocument(document);
            using var tiled = MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"), new() { VerifyTileHashes = true });
            string[] memoryRows = Measure(memory, assets).Select(part => part.Record(map)).ToArray();
            string[] tiledRows = Measure(tiled, assets).Select(part =>
            {
                if (print == $"{map}|{part.Product}|{part.Part}") output.WriteLine(part.Rows);
                return part.Record(map);
            }).ToArray();
            Assert.Equal(memoryRows, tiledRows);
            actual.AddRange(tiledRows);
        }

        if (renew is not null)
            File.WriteAllText(renew, "# map\tproduct\tpart\tsha256\n" + string.Join('\n', actual) + "\n");
        else
            Assert.Equal(File.ReadLines(Path.Combine(root, "render-answers.tsv")).Where(line => !line.StartsWith('#')), actual);
    }

    static IEnumerable<MapScenesPart> Measure(MapDocumentSource source, MapAssetClosure assets)
    {
        var captured = MapScenesWindow.Open(source, assets);
        var full = MapScenesWindow.Whole(source.Manifest.Id);
        var scope = full with
        {
            Surfaces = full.Surfaces with { Limits = full.Surfaces.Limits with { MaxCandidatePatches = 4096 } },
            MotionPaddingMetres = 1,
        };
        var scene = MapScenesWindow.Require(source.Manifest.Id, captured.Acquire(scope));
        return MapScenesRenderProducts.Measure(scene, assets)
            .OrderBy(part => part.Product, StringComparer.Ordinal).ThenBy(part => part.Part, StringComparer.Ordinal);
    }
}
