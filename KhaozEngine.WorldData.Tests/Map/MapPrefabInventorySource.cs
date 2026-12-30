using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal sealed class MapPrefabInventorySource
{
    readonly Dictionary<string, MapAssetGraphFile> _files;

    internal MapPrefabInventorySource(string directory) : this(Directory.GetFiles(directory)
        .Order(StringComparer.Ordinal).ToDictionary(path => "assets/" + Path.GetFileName(path),
            path => new MapAssetGraphFile("bytes", File.ReadAllBytes(path)), StringComparer.Ordinal)) { }

    MapPrefabInventorySource(Dictionary<string, MapAssetGraphFile> files) => _files = files;

    internal MapPrefabInventorySource Fork() => new(new Dictionary<string, MapAssetGraphFile>(_files, StringComparer.Ordinal));

    internal MapAssetGraphSource Reader => new(_files);
    internal Dictionary<string, string> Files => _files.ToDictionary(row => row.Key, row => Convert.ToHexStringLower(row.Value.Bytes));
    internal Dictionary<string, string> Original { get; private set; } = new();

    internal void Snapshot() => Original = Files;
    internal JsonObject Object(string path) => JsonNode.Parse(_files[path].Bytes)!.AsObject();
    internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal MapAssetRef Add(string id, string path, byte[] bytes)
    {
        _files[path] = new("bytes", bytes);
        return new(id, path, Hash(bytes), 1);
    }
}
