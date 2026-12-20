using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

internal static class ManifestOracle
{
    internal const byte DuplicateRootKey = 1;
    internal const byte CallbackException = 2;
    internal const byte UnicodeDecodeFailure = 3;
    private const uint CurrentFormatVersion = 1;

    internal static string Decode(in TileCommand command)
    {
        int offset = command.Opcode == TileOpcode.Migration ? 1 : 0;
        using var stream = new MemoryStream(command.Payload, offset, command.Payload.Length - offset, writable: false);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    internal static JsonObject? Parse(string text) =>
        JsonNode.Parse(text, new JsonNodeOptions { PropertyNameCaseInsensitive = true },
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;

    internal static TileRow[] Evaluate(in TileCommand command)
    {
        bool migration = command.Opcode == TileOpcode.Migration;
        string text = Decode(command);
        JsonObject? root;
        try { root = Parse(text); }
        catch (JsonException ex) { return Refused(26, ex.Path); }
        if (root is null)
            return Refused(25);

        JsonNode? versionNode;
        try { versionNode = root["formatVersion"]; }
        catch (ArgumentException) { return Refused(untyped: DuplicateRootKey); }
        catch (InvalidOperationException) { return Refused(untyped: UnicodeDecodeFailure); }
        if (versionNode is null)
            return Refused(27, "formatVersion");
        if (versionNode is not JsonValue value || !value.TryGetValue(out int version))
            return Refused(28, "formatVersion");
        if (version > CurrentFormatVersion)
            return Refused(29, version: version, supported: (int)CurrentFormatVersion);

        int choice = migration ? command.Payload[0] : 0;
        for (int v = version; v < CurrentFormatVersion; v++)
        {
            switch (choice)
            {
                case 1 or 2 when v == -1:
                    root = new JsonObject { ["FormatVersion"] = 747, ["formatVersion"] = 888, ["id"] = "first" };
                    break;
                case 1 when v == 0 && (int)root["formatVersion"]! == 0:
                    root["id"] = "migrated";
                    root["formatVersion"] = 999;
                    break;
                case 6 when v == 0:
                    break;
                case 5 when v == 0:
                    root["planeHeight"] = JsonNode.Parse("2.5");
                    break;
                case 3:
                    return Refused(31, migrationFrom: v, migrationTo: v + 1);
                case 4:
                    return Refused(untyped: CallbackException);
                default:
                    return Refused(30, version: version, migrationFrom: v, migrationTo: v + 1);
            }
            root["formatVersion"] = v + 1;
        }

        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            WriteIndented = true,
            NewLine = "\n",
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        Header? header;
        try { header = root.Deserialize<Header>(options); }
        catch (JsonException ex) { return Refused(26, ex.Path); }
        catch (InvalidOperationException) { return Refused(untyped: UnicodeDecodeFailure); }
        if (header is null)
            return Refused(32);
        if (header.PlaneCount < 1)
            return Refused(33, "planeCount", planeCount: header.PlaneCount);
        if (!(header.TileSize > 0f))
            return Refused(34, "tileSize", tileSize: header.TileSize);
        if (string.IsNullOrWhiteSpace(header.Id))
            return Refused(35, "id");

        if (command.Opcode == TileOpcode.Metadata)
            return MetadataOracle.Evaluate(header);

        var rows = new List<TileRow>();
        AddHeader(rows, header);
        if (migration)
            AddPrepared(rows, root.ToJsonString(options));
        return rows.ToArray();
    }

    internal static TileRow[] Refused(uint? reason = null, string? field = null, int? version = null, int? supported = null,
        int? planeCount = null, float? tileSize = null, int? migrationFrom = null, int? migrationTo = null, byte untyped = 0) =>
    [
        new(101, TileFieldType.U32, 1),
        new(102, TileFieldType.U32, reason.GetValueOrDefault(), Present: reason.HasValue),
        TileRow.String(103, TileFieldType.Utf8, reason.HasValue ? "world.json" : null),
        TileRow.String(104, TileFieldType.Utf8, field),
        Signed(105, version),
        Signed(106, supported),
        Signed(107, planeCount),
        tileSize.HasValue ? TileRow.Float(108, tileSize.GetValueOrDefault()) : new(108, TileFieldType.F32, Present: false),
        Signed(109, migrationFrom),
        Signed(110, migrationTo),
        new(111, TileFieldType.U8, untyped, Present: untyped != 0),
    ];

    private static TileRow Signed(uint field, int? value) =>
        new(field, TileFieldType.I32, unchecked((uint)value.GetValueOrDefault()), Present: value.HasValue);

    internal static void AddPrepared(List<TileRow> rows, string text)
    {
        rows.Add(new(201, TileFieldType.U8, 1));
        rows.Add(TileRow.String(202, TileFieldType.Utf8, text));
        rows.Add(TileRow.String(203, TileFieldType.Utf8, "world.json"));
    }

    internal static void AddHeader(List<TileRow> rows, Header m)
    {
        rows.Add(new(1, TileFieldType.U32, unchecked((uint)m.FormatVersion)));
        rows.Add(TileRow.String(2, TileFieldType.Utf8, m.Id));
        rows.Add(TileRow.String(3, TileFieldType.Utf8, m.DisplayName));
        rows.Add(TileRow.Float(4, m.TileSize));
        rows.Add(Signed(5, m.PlaneCount));
        rows.Add(TileRow.Float(6, m.PlaneHeight));
        rows.Add(new(7, TileFieldType.I64, unchecked((ulong)m.NextObjectId)));
        rows.Add(Count(8, m.CatalogPaths?.Length));
        rows.Add(Count(9, m.Regions?.Length));
        rows.Add(Count(10, m.Markers?.Length));

        if (m.CatalogPaths is { } paths)
            foreach (string? path in paths)
                rows.Add(TileRow.String(11, TileFieldType.Utf8, path));
        if (m.Regions is { } regions)
            foreach (Region? region in regions)
            {
                rows.Add(new(12, TileFieldType.Bool, region is null ? 0u : 1u));
                if (region is null) continue;
                rows.Add(Signed(13, region.Rx));
                rows.Add(Signed(14, region.Rz));
                rows.Add(TileRow.String(15, TileFieldType.Utf8, region.Hash));
            }
        if (m.Markers is { } markers)
            foreach (Marker? marker in markers)
            {
                rows.Add(new(16, TileFieldType.Bool, marker is null ? 0u : 1u));
                if (marker is null) continue;
                rows.Add(TileRow.String(17, TileFieldType.Utf8, marker.Name));
                rows.Add(Signed(18, marker.X));
                rows.Add(Signed(19, marker.Z));
                rows.Add(Signed(20, marker.Plane));
                rows.Add(Count(21, marker.Tags?.Length));
                if (marker.Tags is { } tags)
                    foreach (string? tag in tags)
                        rows.Add(TileRow.String(22, TileFieldType.Utf8, tag));
            }
    }

    private static TileRow Count(uint field, int? count) =>
        new(field, TileFieldType.U32, (uint)count.GetValueOrDefault(), Present: count.HasValue);

    internal sealed class Header
    {
        [JsonPropertyName("$schema")] public string? Schema { get; set; }
        public int FormatVersion { get; set; }
        public string? Id { get; set; } = "";
        public string? DisplayName { get; set; } = "";
        public float TileSize { get; set; } = TileOracleWitness.DefaultTileSize;
        public int PlaneCount { get; set; } = TileOracleWitness.DefaultPlaneCount;
        public float PlaneHeight { get; set; } = TileOracleWitness.DefaultPlaneHeight;
        public string?[]? CatalogPaths { get; set; } = new string?[0];
        public long NextObjectId { get; set; } = 1;
        public Region?[]? Regions { get; set; } = new Region?[0];
        public MetadataOracle.Layer?[]? FoliageLayers { get; set; }
        public MetadataOracle.Clearance? Clearance { get; set; }
        public Marker?[]? Markers { get; set; } = new Marker?[0];
    }

    internal sealed class Region
    {
        public int Rx { get; set; }
        public int Rz { get; set; }
        public string? Hash { get; set; } = "";
    }

    internal sealed class Marker
    {
        public string? Name { get; set; } = "";
        public int X { get; set; }
        public int Z { get; set; }
        public int Plane { get; set; }
        public string?[]? Tags { get; set; }
    }
}
