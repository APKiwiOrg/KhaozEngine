using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.Serialization;

namespace KhaozEngine.TileWorld;

internal static class TileManifestMigration
{
    internal static byte[]? Prepare(string text, string path, TileWorldLoadOptions options)
    {
        JsonObject root;
        int version;
        try
        {
            if (Jsonc.ParseNode(text) is not JsonObject obj ||
                obj["formatVersion"] is not JsonValue value || !value.TryGetValue(out version) ||
                version >= TileWorldFile.CurrentFormatVersion)
                return null;
            root = obj;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            // Native admission supplies the refusal for an unreadable root or version.
            return null;
        }

        for (int v = version; v < TileWorldFile.CurrentFormatVersion; v++)
        {
            if (!options.Migrations.TryGetValue(v, out var step))
                throw new TileWorldException(TileWorldRefusal.ManifestMigrationMissing,
                    $"{path}: formatVersion {version} needs a migration from {v} to {v + 1}, and none is registered")
                { SourceName = path, FormatVersion = version, MigrationFrom = v, MigrationTo = v + 1 };
            root = step(root)
                ?? throw new TileWorldException(TileWorldRefusal.ManifestMigrationReturnedNull,
                    $"{path}: migration from formatVersion {v} returned null")
                { SourceName = path, MigrationFrom = v, MigrationTo = v + 1 };
            root["formatVersion"] = v + 1;
        }

        try { return JsonSerializer.SerializeToUtf8Bytes(root, TileWorldJson.Manifest); }
        catch (JsonException ex)
        {
            throw new TileWorldException(TileWorldRefusal.ManifestJsonMalformed, $"{path}: {ex.Message}", ex)
            { SourceName = path, Field = ex.Path };
        }
    }
}
