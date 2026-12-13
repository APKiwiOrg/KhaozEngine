using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.Serialization;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.WorldData;

internal enum ManifestInputTag : byte { Original = 0, MigratedOriginal = 1, TrustedLive = 2 }

internal readonly record struct ManifestInput(ManifestInputTag Tag, string SourceName, byte[] Utf8);

internal static class TileMigrationAdapter
{
    internal static ManifestInput Prepare(string path, TileWorldLoadOptions options)
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TileWorldException(TileWorldRefusal.ManifestReadFailed, $"{path}: cannot read world manifest. {ex.Message}", ex)
            { SourceName = path };
        }

        JsonObject root;
        try
        {
            root = Jsonc.ParseNode(text) as JsonObject
                ?? throw new TileWorldException(TileWorldRefusal.ManifestNotObject, $"{path}: manifest is not a JSON object")
                { SourceName = path };
        }
        catch (JsonException ex)
        {
            throw new TileWorldException(TileWorldRefusal.ManifestJsonMalformed, $"{path}: {ex.Message}", ex)
            { SourceName = path, Field = ex.Path };
        }

        JsonNode versionNode = root["formatVersion"]
            ?? throw new TileWorldException(TileWorldRefusal.ManifestFormatVersionMissing, $"{path}: manifest has no formatVersion")
            { SourceName = path, Field = "formatVersion" };
        if (versionNode is not JsonValue value || !value.TryGetValue(out int version))
            throw new TileWorldException(TileWorldRefusal.ManifestFormatVersionNotInteger, $"{path}: formatVersion must be an integer")
            { SourceName = path, Field = "formatVersion" };
        const int current = TileWorldFile.CurrentFormatVersion;
        if (version > current)
            throw new TileWorldException(TileWorldRefusal.ManifestFormatVersionUnsupported, $"{path}: formatVersion {version} is newer than {current}")
            { SourceName = path, FormatVersion = version, SupportedFormatVersion = current };

        for (int v = version; v < current; v++)
        {
            if (!options.Migrations.TryGetValue(v, out var step))
                throw new TileWorldException(TileWorldRefusal.ManifestMigrationMissing, $"{path}: no migration from formatVersion {v}")
                { SourceName = path, FormatVersion = version, MigrationFrom = v, MigrationTo = v + 1 };
            root = step(root)
                ?? throw new TileWorldException(TileWorldRefusal.ManifestMigrationReturnedNull, $"{path}: migration from formatVersion {v} returned null")
                { SourceName = path, MigrationFrom = v, MigrationTo = v + 1 };
            root["formatVersion"] = v + 1;
        }

        try
        {
            if (version != current)
                return new(ManifestInputTag.MigratedOriginal, path, JsonSerializer.SerializeToUtf8Bytes(root, TileWorldJson.Manifest));

            // JsonNode defers decoding escaped surrogate code units until it writes the document.
            if (text.Contains("\\uD", StringComparison.OrdinalIgnoreCase))
            {
                using var writer = new Utf8JsonWriter(Stream.Null);
                root.WriteTo(writer, TileWorldJson.Manifest);
            }
            return new(ManifestInputTag.Original, path, Encoding.UTF8.GetBytes(text));
        }
        catch (JsonException ex)
        {
            throw new TileWorldException(TileWorldRefusal.ManifestJsonMalformed, $"{path}: {ex.Message}", ex)
            { SourceName = path, Field = ex.Path };
        }
    }
}
