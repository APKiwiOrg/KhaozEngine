using System;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.WorldData.MapScenes;

internal static class MapScenesWindow
{
    internal static MapSceneScope Full { get; } = Create(-8, -8, 16, 12);
    internal static MapSceneScope MovedPool { get; } = Create(4, -24, 6, -21);
    internal static MapSceneScope PoolBeforeMove { get; } = Create(5, -7, 7, -5);
    internal static MapSceneScope Whole(string map) => map == "yard" ? Create(-8, -32, 72, 0) : Full;
    internal static MapSceneScope Border(string map) => map switch
    {
        "cave" => Create(2, 2.5f, 6, 3.5f),
        "yard" => Create(-2, -6, 4, -1),
        "stacked" => Create(6, -3, 8, -1),
        _ => Create(-1, -1, 2, 2),
    };

    internal static MapSceneSource Open(MapDocumentSource source, MapAssetClosure assets)
    {
        MapSceneSourceResult result = MapSceneSource.Capture(source, assets);
        return result.Source ?? throw new InvalidOperationException($"Cannot capture {source.Manifest.Id}: {result.Status}. {string.Join("\n", result.Findings)}");
    }

    internal static MapScopedScene Require(string name, MapScopedSceneResult result)
    {
        if (result.Witness.CompleteForScope && result.Scene is { } scene) return scene;
        throw new InvalidOperationException($"Cannot acquire {name}: {result.Status}. {string.Join("\n", result.Findings)}");
    }

    internal static MapSceneScope Create(float minX, float minZ, float maxX, float maxZ) =>
        new(new(WorldFrame.Origin, new(minX, minZ), new(maxX, maxZ), null, null,
            Enum.GetValues<MapSurfaceRole>(), null, new()), new(minX, -64, minZ, maxX, 32, maxZ), MapSceneChannels.All);
}
