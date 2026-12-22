using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Json.Schema;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.MetadataOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

internal static class CatalogSchemaOracle
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    internal const string Source = "catalog.json";
    internal const string Schema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "https://khaozengine.dev/schemas/tileworld.catalog.schema.json",
          "title": "KhaozEngine tile world catalog",
          "type": "object",
          "properties": {
            "$schema": { "type": "string" },
            "materials": {
              "type": "array",
              "items": {
                "type": "object",
                "required": ["id", "name", "color"],
                "properties": {
                  "id": { "type": "integer", "minimum": 1, "maximum": 65535 },
                  "name": { "type": "string", "minLength": 1 },
                  "color": { "type": "string", "pattern": "^#[0-9a-fA-F]{6}$" },
                  "texture": { "type": "string" },
                  "normalTexture": { "type": "string" },
                  "roughnessTexture": { "type": "string" },
                  "heightTexture": { "type": "string" },
                  "heightBlendSharpness": { "type": "number", "minimum": 1, "maximum": 64 },
                  "feather": {
                    "type": "object",
                    "properties": {
                      "widthMetres": { "type": "number", "exclusiveMinimum": 0 },
                      "breakup": { "type": "number", "minimum": 0, "maximum": 1 }
                    },
                    "additionalProperties": false
                  },
                  "antiTiling": { "type": "string", "enum": ["None", "Offset", "Rotate"] },
                  "kind": { "type": "string", "enum": ["Ground", "Water"] },
                  "tilesPerMetre": { "type": "number", "minimum": 0.01 },
                  "steep": {
                    "type": "object",
                    "required": ["material"],
                    "properties": {
                      "material": { "type": "integer", "minimum": 1, "maximum": 65535 },
                      "fromDegrees": { "type": "number", "exclusiveMinimum": 0, "exclusiveMaximum": 90 },
                      "toDegrees": { "type": "number", "exclusiveMinimum": 0, "exclusiveMaximum": 90 }
                    },
                    "additionalProperties": false
                  }
                },
                "additionalProperties": false
              }
            },
            "archetypes": {
              "type": "array",
              "items": {
                "type": "object",
                "required": ["id", "name", "meshRef"],
                "properties": {
                  "id": { "type": "string", "minLength": 1 },
                  "name": { "type": "string", "minLength": 1 },
                  "meshRef": { "type": "string", "minLength": 1 },
                  "lodMeshRef": { "type": "string" },
                  "sizeX": { "type": "integer", "minimum": 1, "maximum": 64 },
                  "sizeZ": { "type": "integer", "minimum": 1, "maximum": 64 },
                  "collisionKind": { "type": "string", "enum": ["None", "Solid", "Wall", "WallCorner", "Diagonal"] },
                  "isRoof": { "type": "boolean" },
                  "interactive": { "type": "boolean" },
                  "yawOffsetDegrees": { "type": "number" },
                  "tags": { "type": "array", "items": { "type": "string" } },
                  "walkSurfaces": {
                    "type": "array",
                    "items": {
                      "type": "object",
                      "required": ["height"],
                      "properties": {
                        "height": { "type": "number" },
                        "minX": { "type": "number" },
                        "maxX": { "type": "number" },
                        "minZ": { "type": "number" },
                        "maxZ": { "type": "number" }
                      },
                      "additionalProperties": false
                    }
                  },
                  "collisionHeight": { "type": "number", "exclusiveMinimum": 0 },
                  "collisionBoxes": {
                    "type": "array",
                    "items": {
                      "type": "object",
                      "required": ["minX", "maxX", "maxY", "minZ", "maxZ"],
                      "properties": {
                        "minX": { "type": "number" },
                        "maxX": { "type": "number" },
                        "minY": { "type": "number" },
                        "maxY": { "type": "number" },
                        "minZ": { "type": "number" },
                        "maxZ": { "type": "number" },
                        "yawDegrees": { "type": "number" }
                      },
                      "additionalProperties": false
                    }
                  }
                },
                "additionalProperties": false
              }
            }
          },
          "additionalProperties": false
        }

        """;

    internal static void CheckInput(byte[] payload) => _ = StrictUtf8.GetCharCount(payload);

    internal static string Decode(byte[] payload) => StrictUtf8.GetString(payload);

    internal static TileRow[] Evaluate(in TileCommand command)
    {
        string json = Decode(command.Payload);
        var options = new BuildOptions { SchemaRegistry = new SchemaRegistry() };
        var schema = JsonSchema.FromText(Schema, options);
        try
        {
            using var doc = JsonDocument.Parse(json,
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            EvaluationResults result;
            try { result = schema.Evaluate(doc.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List }); }
            catch (InvalidOperationException) { return UnicodeFailure(); }
            if (result.IsValid) return Rows(null, null, null, 0, null, null);
            var locations = new List<string>();
            var findings = new List<TileRow>();
            Collect(result, doc.RootElement, locations, findings);
            return Rows(49, Source, null, 0, locations, findings);
        }
        catch (JsonException error)
        {
            return Rows(48, Source, error.Path, 1, null, null);
        }
    }

    private static void Collect(EvaluationResults result, JsonElement instance, List<string> locations, List<TileRow> findings)
    {
        if (result.IsValid) return;
        if (result.Errors is not null)
        {
            string? propertyName = null;
            if (result.InstanceLocation.SegmentCount > 0 && result.InstanceLocation.GetParent() is { } parent &&
                parent.Evaluate(instance) is { ValueKind: JsonValueKind.Object })
                propertyName = result.InstanceLocation.GetSegment(result.InstanceLocation.SegmentCount - 1).ToString()
                    .Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            string[] keys = new string[result.Errors.Count];
            result.Errors.Keys.CopyTo(keys, 0);
            foreach (string errorKeyword in keys)
            {
                string? keyword = errorKeyword;
                if (keyword is "false" or "")
                    keyword = result.EvaluationPath.SegmentCount > 0 &&
                        result.EvaluationPath.GetSegment(result.EvaluationPath.SegmentCount - 1).Equals("additionalProperties")
                        ? "additionalProperties" : null;
                string location = result.InstanceLocation.ToString();
                if (!locations.Contains(location)) locations.Add(location);
                findings.Add(S(173, location));
                findings.Add(S(174, keyword));
                findings.Add(S(175, propertyName));
            }
        }
        if (result.Details is not null)
            for (int i = 0; i < result.Details.Count; i++) Collect(result.Details[i], instance, locations, findings);
    }

    internal static TileRow[] UnicodeFailure() =>
        Rows(null, null, null, 0, null, null, ManifestOracle.UnicodeDecodeFailure);

    internal static TileRow[] Rows(uint? reason, string? source, string? path, byte cause,
        List<string>? locations, List<TileRow>? findings, byte untyped = 0)
    {
        var rows = new List<TileRow>
        {
            new(101, TileFieldType.U32, reason.HasValue || untyped != 0 ? 1u : 0u),
            new(102, TileFieldType.U32, reason.GetValueOrDefault(), Present: reason.HasValue),
            S(103, source), S(104, path),
        };
        if (untyped != 0)
            rows.Add(new(111, TileFieldType.U8, untyped));
        rows.Add(new(112, TileFieldType.U8, cause));
        rows.Add(new(170, TileFieldType.U32, (uint)(locations?.Count ?? 0), Present: locations is not null));
        if (locations is not null)
            for (int i = 0; i < locations.Count; i++) rows.Add(S(171, locations[i]));
        rows.Add(new(172, TileFieldType.U32, (uint)(findings?.Count ?? 0) / 3, Present: findings is not null));
        if (findings is not null)
            for (int i = 0; i < findings.Count; i++) rows.Add(findings[i]);
        return rows.ToArray();
    }
}
