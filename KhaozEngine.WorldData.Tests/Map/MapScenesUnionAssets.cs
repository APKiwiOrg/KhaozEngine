using System;
using System.IO;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;

namespace KhaozEngine.Tests.WorldData.MapScenes;

/// <summary>The assets of the shore map and of the small prefab that the placement maps share.</summary>
internal sealed class MapScenesUnionAssets(string root) : IMapAssetSource
{
    readonly MapDirectoryAssetSource _shore = new(Path.Combine(root, "maps", "shore"));
    readonly MapDirectoryAssetSource _union = new(Path.Combine(root, "placement-cell-union"));

    public ReadOnlyMemory<byte> Read(MapAssetRef reference) =>
        (reference.Id.StartsWith("placement-union-", StringComparison.Ordinal) ? _union : _shore).Read(reference);
}
