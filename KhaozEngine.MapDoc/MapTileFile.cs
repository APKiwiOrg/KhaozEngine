using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using KhaozEngine.Serialization;

namespace KhaozEngine.MapDoc;

/// <summary>Names and parses the per-tile files of a tiled document.
/// <para>A tile file is CONTENT-ADDRESSED: its name carries the signed tile coordinate verbatim followed by
/// that tile's full canonical SHA-256 in lower hex. That is what makes the manifest rename the document's
/// only mutation, so a crash at any instant leaves a document that is entirely the old version or entirely
/// the new one. The digest is never shortened, because a truncated digest reintroduces the overwrite hazard
/// at low probability, and a low-probability data-loss path inside a save routine is worse than a
/// 77-character file name nobody types.</para>
/// <para>Every integer in a file name is formatted with <see cref="CultureInfo.InvariantCulture"/>, and no
/// code path anywhere parses an integer back out of a file name: the manifest is the sole authority on which
/// tiles exist, what they hash to, and therefore what each one is called. Under ICU, <c>sv-SE</c> and
/// <c>fi-FI</c> format a negative integer with U+2212 MINUS SIGN rather than U+002D HYPHEN-MINUS, so a world
/// with any negative tile coordinate would otherwise write differently named files on a Swedish
/// workstation.</para></summary>
internal static class MapTileFile
{
    internal const string TilesDirectory = "tiles";
    internal const string TempSuffix = ".tmp";

    /// <summary>Shard directory for a tile: <c>tile &gt;&gt; 4</c>, an arithmetic shift so it floors for
    /// negatives. Caps a directory at 256 tile coordinates. A filesystem and git nicety, never a load unit:
    /// nothing ever reads a shard.</summary>
    internal static string ShardName(MapTileCoord c) =>
        string.Create(CultureInfo.InvariantCulture, $"s_{c.X >> 4}_{c.Z >> 4}");

    internal static string FileName(MapTileCoord c, string hash) =>
        string.Create(CultureInfo.InvariantCulture, $"t_{c.X}_{c.Z}.{hash}.json");

    internal static string ShardPath(string directory, MapTileCoord c) =>
        Path.Combine(directory, TilesDirectory, ShardName(c));

    internal static string PathOf(string directory, MapTileCoord c, string hash) =>
        Path.Combine(ShardPath(directory, c), FileName(c, hash));

    /// <summary>Reads, parses and validates one tile file. Loud-fail, like every other map-document read:
    /// dev-authored content fails a boot rather than being quarantined.</summary>
    internal static MapTileContent Read(string directory, MapTileCoord coord, string hash,
                                        MapDocumentLoadOptions options, float tileSize, float sculptCellSize)
    {
        string path = PathOf(directory, coord, hash);
        string json;
        try { json = MapFileReader.Text(path, options.Limits.TileBytes, bytes => options.Limits.TileRead(bytes, directory, coord, path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new MapDocumentException(MapDocumentRefusal.DocumentTileReadFailed,
                $"{directory}: tile ({coord.X}, {coord.Z}) at '{FileName(coord, hash)}' cannot be read. {ex.Message}", ex)
            { SourceName = directory, Tile = coord, Path = path, ExpectedHash = hash };
        }

        MapTileContent content = Parse(json, directory, coord, hash, options.Registry, options.Limits);
        MapTileValidator.Validate(content, directory, FileName(coord, hash), tileSize, sculptCellSize);

        if (options.VerifyTileHashes)
        {
            string actual = MapDocumentHash.OfLists(content.Lists, options.Registry);
            if (!string.Equals(actual, hash, StringComparison.Ordinal))
                throw new MapDocumentException(MapDocumentRefusal.DigestMismatch,
                    $"{directory}: tile ({coord.X}, {coord.Z}) hashes to {actual} but the manifest names it {hash}.")
                { SourceName = directory, Tile = coord, Path = PathOf(directory, coord, hash), DigestKind = "tile lists", ExpectedHash = hash, ActualHash = actual };
        }
        return content;
    }

    internal static MapTileContent Parse(string json, string where, MapTileCoord coord, string hash,
                                         MapDocRegistry registry, MapFileLimits? limits = null)
    {
        limits ??= MapFileLimits.Shipped;
        string path = PathOf(where, coord, hash);
        MapTileFileDoc dto;
        try
        {
            using JsonDocument document = Jsonc.ParseDocument(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new MapDocumentException(MapDocumentRefusal.SchemaObjectRequired, $"{where}: tile ({coord.X}, {coord.Z}) root must be a JSON object.")
                { SourceName = where, FieldPath = "$", Tile = coord, Path = path };
            long rows = RowCount(document.RootElement);
            if (rows > limits.TileRows) throw limits.RowsRead(rows, where, coord, path);
            MapDocumentMembers.RequireUniqueMembers(document.RootElement, where);
            MapDocumentMembers.ValidateTile(document.RootElement, where);
            JsonObject root = JsonObject.Create(document.RootElement, Jsonc.NodeOptions)!;
            dto = MapDocumentJsonErrors.RequireDeserializedValue(root.Deserialize<MapTileFileDoc>(MapDocumentFile.CreateOptions(registry, write: false)),
                $"{where}: tile ({coord.X}, {coord.Z}) deserialized to null.", where, coord, path);
        }
        catch (MapDocumentException ex) when (ex.Reason is not null)
        {
            throw ex.WithSourceName(where, ex.Message, coord, path);
        }
        catch (JsonException ex)
        {
            throw MapDocumentJsonErrors.Wrap(ex, where,
                $"{where}: tile ({coord.X}, {coord.Z}) at '{FileName(coord, hash)}' is invalid JSON. {ex.Message}", coord, path);
        }

        var sculpt = new List<MapSculptTile>(dto.Sculpt.Count);
        foreach (MapSculptTileDoc t in dto.Sculpt)
        {
            try { sculpt.Add(new MapSculptTile(t.TileX, t.TileZ, t.Deltas)); }
            catch (ArgumentException ex)
            {
                throw new MapDocumentException(MapDocumentRefusal.SchemaMalformed,
                    $"{where}: tile ({coord.X}, {coord.Z}) in '{FileName(coord, hash)}': sculpt tile " +
                    $"({t.TileX}, {t.TileZ}): {ex.Message}", ex)
                { SourceName = where, Tile = coord, Path = path, FieldPath = $"$.sculpt[{sculpt.Count}].deltas" };
            }
        }
        return new MapTileContent(coord, dto.Placements, dto.Spawns, dto.PlayerSpawns, sculpt);
    }

    /// <summary>The elements of the four lists, counted before a row is made of one.</summary>
    static long RowCount(JsonElement root)
    {
        long rows = 0;
        foreach (JsonProperty member in root.EnumerateObject())
            if (member.Value.ValueKind == JsonValueKind.Array && IsRowList(member)) rows += member.Value.GetArrayLength();
        return rows;
    }

    static bool IsRowList(JsonProperty member)
    {
        string name;
        try { name = member.Name; }
        catch (InvalidOperationException) { return false; }   // Not a name in UTF-16, which the member checks refuse.
        return name.Equals("placements", StringComparison.OrdinalIgnoreCase) || name.Equals("spawns", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("playerSpawns", StringComparison.OrdinalIgnoreCase) || name.Equals("sculpt", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>The on-disk shape of a tile file: an optional <c>$schema</c> annotation plus exactly four lists,
/// and nothing else. <c>$schema</c> is deserialized only so the closed-shape reader does not trip over it.
/// Nothing reads the value, and it never enters the tile hash.</summary>
internal sealed class MapTileFileDoc
{
    [JsonPropertyName("$schema")]
    public string? Schema { get; set; }

    public List<MapPlacement> Placements { get; set; } = new();
    public List<MapSpawn> Spawns { get; set; } = new();
    public List<MapPlayerSpawn> PlayerSpawns { get; set; } = new();
    public List<MapSculptTileDoc> Sculpt { get; set; } = new();
}

/// <summary>One sculpt tile as it sits in a tile file, the same <c>{ tileX, tileZ, deltas[] }</c> shape the
/// monolithic <c>terrainOverrides.tiles</c> entries use.</summary>
internal sealed class MapSculptTileDoc
{
    public int TileX { get; set; }
    public int TileZ { get; set; }
    public float[] Deltas { get; set; } = Array.Empty<float>();
}
