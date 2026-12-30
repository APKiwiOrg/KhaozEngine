using System;
using System.Collections.Generic;
using System.Text.Json;

namespace KhaozEngine.TileWorld;

internal static class TileWriteBudget
{
    internal const int MiB = 1024 * 1024;
    internal const int RegionBytes = 64 * MiB;
    internal const int ManifestBytes = 128 * MiB;
    internal const int PrefabBytes = 128 * MiB;
    internal const int CatalogBytes = 64 * MiB;
    internal const int JsonTokens = 2_097_152;
    internal const int Planes = 256;
    internal const int PrefabSamples = 16_777_216;

    internal static void Check(ReadOnlySpan<byte> payload, int maxBytes, string source, RegionCoord? region = null)
    {
        if (payload.Length > maxBytes) throw Limit(source, "bytes", payload.Length, maxBytes, region);
        if (payload.Length <= MiB) return;
        if (payload.StartsWith("\uFEFF"u8)) payload = payload[3..];
        var reader = new Utf8JsonReader(payload, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        int count = 0;
        while (reader.Read())
            if (reader.TokenType is not (JsonTokenType.EndArray or JsonTokenType.EndObject) && ++count > JsonTokens)
                throw Limit(source, "jsonTokens", count, JsonTokens, region);
    }

    internal static TileWorldException Limit(string source, string field, long actual, long limit, RegionCoord? region = null) =>
        new(TileWorldRefusal.WorldFileLimitExceeded, $"{source}: {field} {actual} exceeds the limit of {limit}.")
        { SourceName = source, Region = region, Field = field, Actual = actual, Limit = limit };
}
