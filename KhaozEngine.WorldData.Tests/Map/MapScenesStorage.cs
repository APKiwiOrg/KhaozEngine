using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;

namespace KhaozEngine.Tests.WorldData.MapScenes;

internal static class MapScenesStorage
{
    internal const string Monolithic = "whole.json";
    internal const string Tiled = "tiled";
    internal const string Answers = "answers.tsv";
    internal static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "maps");
    internal static MapDocumentLoadOptions Verify() => new() { VerifyTileHashes = true };

    internal static MapAssetClosure ReadAssets(string directory, MapDocument document) =>
        MapAssetClosure.Load(document.NativeAssets, new MapDirectoryAssetSource(directory));

    internal static void Write(string directory, MapDocument document, MapAssetClosure assets, IMapAssetSource source)
    {
        Directory.CreateDirectory(directory);
        Directory.CreateDirectory(Path.Combine(directory, "assets"));
        foreach (MapAssetRef reference in assets.CapturedResources.Select(r => r.Reference))
            File.WriteAllBytes(Path.Combine(directory, reference.Path), source.Read(reference).Span);
        MapDocumentFile.Save(document, Path.Combine(directory, Monolithic));
        MapDocumentFile.SaveTiled(document, Path.Combine(directory, Tiled));
    }

    internal static void WriteMaps(string directory)
    {
        foreach (string name in MapScenesBuilder.Names) Add(name, MapScenesBuilder.Build(name));
        foreach (string name in MapScenesBuildings.Names) Add(name, MapScenesBuildings.Build(name));
        MapScenesRefusals.Write(directory);

        void Add(string name, (MapDocument Document, MapAssetClosure Assets, IMapAssetSource Source) map) =>
            Write(Path.Combine(directory, name), map.Document, map.Assets, map.Source);
    }

    internal static void Renew(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new InvalidOperationException("Choose an empty destination for the public map fixtures.");
        WriteMaps(directory);
        File.WriteAllText(Path.Combine(directory, Answers),
            "# map\tproduct\tpart\tsha256 or refusal identifiers\n" + string.Join('\n', Parts(directory).Select(row => row.Part.Record(row.Map))) + "\n");
    }

    internal static IEnumerable<(string Map, MapScenesPart Part)> Parts(string directory)
    {
        foreach (string name in MapScenesBuilder.Names.Order(StringComparer.Ordinal))
        {
            IEnumerable<MapScenesPart> parts = MapScenesOracle.Stored(name, Path.Combine(directory, name));
            if (name == "river") parts = parts.Concat(MapScenesRefusals.Read(directory));
            foreach (var part in parts.OrderBy(part => part.Product, StringComparer.Ordinal).ThenBy(part => part.Part, StringComparer.Ordinal))
                yield return (name, part);
        }
    }

    internal static string[] Files(string directory) => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
        .Select(file => Path.GetRelativePath(directory, file).Replace(Path.DirectorySeparatorChar, '/'))
        .Order(StringComparer.Ordinal).ToArray();
}
