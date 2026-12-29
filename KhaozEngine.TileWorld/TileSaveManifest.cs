using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace KhaozEngine.TileWorld;

internal sealed class TileSaveManifest
{
    internal static readonly string PlaceholderHash = new('0', 64);
    internal byte[] Bytes { get; }

    private readonly Dictionary<RegionCoord, int> _hashOffsets = new();

    internal TileSaveManifest(TileWorldManifest manifest, string source, int regionsToWrite)
    {
        Bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, TileWorldJson.Manifest);
        if (TileWriteBudget.Manifest(manifest).NeedsExact(TileWriteBudget.ManifestBytes))
            TileWriteBudget.Check(Bytes, TileWriteBudget.ManifestBytes, source);
        if (regionsToWrite == 0) return;

        var reader = new Utf8JsonReader(Bytes);
        while (reader.Read())
        {
            if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName ||
                !reader.ValueTextEquals("regions"u8)) continue;
            reader.Read();
            RecordHashOffsets(ref reader, manifest.Regions);
            break;
        }
        if (_hashOffsets.Count != regionsToWrite)
            throw new InvalidOperationException("The serialized manifest is missing region hash placeholders.");
    }

    private void RecordHashOffsets(ref Utf8JsonReader reader, List<TileWorldManifestRegion> rows)
    {
        int rowIndex = -1;
        while (reader.Read() && !(reader.CurrentDepth == 1 && reader.TokenType == JsonTokenType.EndArray))
        {
            if (reader.CurrentDepth == 2 && reader.TokenType == JsonTokenType.StartObject)
                rowIndex++;
            if (reader.CurrentDepth != 3 || reader.TokenType != JsonTokenType.PropertyName ||
                !reader.ValueTextEquals("hash"u8)) continue;
            reader.Read();
            TileWorldManifestRegion row = rows[rowIndex];
            // A carried hash can have the same text as the placeholder.
            if (!ReferenceEquals(row.Hash, PlaceholderHash)) continue;
            if (reader.TokenType != JsonTokenType.String || reader.ValueIsEscaped ||
                reader.ValueSpan.Length != PlaceholderHash.Length)
                throw new InvalidOperationException("A serialized region hash placeholder has an unexpected size.");
            _hashOffsets.Add(new(row.Rx, row.Rz), checked((int)reader.TokenStartIndex + 1));
        }
    }

    internal void SetRegionHash(RegionCoord coord, string hash) =>
        Encoding.ASCII.GetBytes(hash.AsSpan(), Bytes.AsSpan(_hashOffsets[coord], PlaceholderHash.Length));
}
