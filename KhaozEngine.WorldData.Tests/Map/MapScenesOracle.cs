using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapScenes;

internal static class MapScenesOracle
{
    internal static IEnumerable<MapScenesPart> Stored(string map, string directory)
    {
        string tiled = Path.Combine(directory, MapScenesStorage.Tiled);
        MapDocument document = MapDocumentFile.LoadTiled(tiled, MapScenesStorage.Verify());
        MapAssetClosure assets = MapScenesStorage.ReadAssets(directory, document);
        using var source = MapDocumentSource.OpenTiled(tiled, MapScenesStorage.Verify());
        return Measure(map, document, assets, source, MapStoredSurfaceSource.Open(tiled));
    }

    internal static MapScenesPart[] Measure(string map, MapDocument document, MapAssetClosure assets, MapDocumentSource source,
        MapStoredSurfaceSource? stored = null)
    {
        var parts = Digests(document, assets, stored).ToList();
        var captured = MapScenesWindow.Open(source, assets);
        var whole = captured.Acquire(MapScenesWindow.Whole(map));
        var border = captured.Acquire(MapScenesWindow.Border(map));
        var scene = MapScenesWindow.Require(map, whole);
        _ = MapScenesWindow.Require(map + " border", border);
        parts.Add(MapScenesPart.Trace("acquisition", "full", MapScenesProducts.Acquisition(captured, whole)));
        parts.Add(MapScenesPart.Trace("acquisition", "border", MapScenesProducts.Acquisition(captured, border)));
        var queries = MapScenesQueries.Measure(map, scene);
        parts.Add(MapScenesPart.Trace("points", "space", queries.Space));
        parts.Add(MapScenesPart.Trace("points", "ground", queries.Ground));
        parts.Add(MapScenesPart.Trace("points", "water", queries.Water));
        parts.Add(MapScenesPart.Trace("placements", "roofs", MapScenesObjects.Placements(map, scene)));
        foreach (var (part, writer) in MapScenesProducts.Faces(scene))
            parts.Add(MapScenesPart.Trace("faces", part, writer));
        foreach (var (part, writer) in MapScenesProducts.Water(scene))
            parts.Add(MapScenesPart.Trace("water", part, writer));
        foreach (var (part, writer) in MapScenesObjects.Plants(captured, scene))
            parts.Add(MapScenesPart.Trace("plants", part, writer));
        return parts.OrderBy(p => p.Product, StringComparer.Ordinal).ThenBy(p => p.Part, StringComparer.Ordinal).ToArray();
    }

    static IEnumerable<MapScenesPart> Digests(MapDocument document, MapAssetClosure assets, MapStoredSurfaceSource? stored)
    {
        yield return new("digest", "root", stored?.RootSha256 ?? MapSurfaceSemantics.RootDigest(document));
        yield return new("digest", "authored-content", stored?.IdentityContentDigest(assets) ?? MapAuthoredContentDigest.Compute(document));
        yield return new("digest", "whole-identity", stored is null
            ? MapAuthoredIdentityV2.Compute(document, assets, MapScenesBuilder.Options)
            : MapAuthoredIdentityV2.Compute(stored, assets, MapScenesBuilder.Options));
        yield return new("digest", "world-hash", MapDocumentHash.OfWorld(document));
        if (stored is null)
            foreach (var pair in document.Surfaces.Patches)
                yield return new("digest", "patch/" + MapScenesProducts.PatchId(pair.Key), MapSurfaceSemantics.PatchDigest(pair.Value));
        else
            foreach (var entry in stored.EnumeratePinnedEntries(null))
                yield return new("digest", "patch/" + MapScenesProducts.PatchId(entry.Key), stored.IdentityPatchDigest(entry, null));
    }
}
