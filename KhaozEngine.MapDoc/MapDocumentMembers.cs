using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KhaozEngine.MapDoc;

/// <summary>Checks closed members before DTO deserialization, and required members within native blocks.
/// Legacy defaults and open registry-owned features remain supported. Not a general JSON Schema engine.</summary>
internal static class MapDocumentMembers
{
    static readonly JsonObject Schema = JsonNode.Parse(MapDocumentSchema.GetJson())!.AsObject();

    static readonly JsonObject Manifest = JsonNode.Parse(MapDocumentSchema.GetManifestJson())!.AsObject();
    static readonly JsonObject Tile = JsonNode.Parse(MapDocumentSchema.GetTileJson())!.AsObject();

    internal static void ValidateManifest(JsonElement root, string where) => Check(root, Manifest, new(), native: false, where);
    internal static void ValidateTile(JsonElement root, string where) => Check(root, Tile, new(), native: false, where);
    internal static void Validate(JsonElement root, string where) => Check(root, Schema, new(), native: false, where);

    /// <summary>Refuses an object that has a name twice, compared without case as every reader of a map looks names up.
    /// No node is made, so a long list costs no memory here.</summary>
    internal static void RequireUniqueMembers(JsonElement root, string where) =>
        RequireUnique(root, new(StringComparer.OrdinalIgnoreCase), new(), where);

    static void RequireUnique(JsonElement node, HashSet<string> shared, MapJsonPlace place, string where)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            // Clearing a set costs its largest size, so only small objects share one.
            const int sharedCount = 64;
            int count = node.GetPropertyCount();
            HashSet<string> names = count <= sharedCount ? shared : new(count, StringComparer.OrdinalIgnoreCase);
            names.Clear();
            foreach (JsonProperty member in node.EnumerateObject())
                if (!names.Add(member.Name))
                    throw new MapDocumentException(MapDocumentRefusal.SchemaMemberDuplicate, $"{where}: duplicate property '{member.Name}'.")
                    { SourceName = where, FieldPath = place.FieldPath };
            foreach (JsonProperty member in node.EnumerateObject())
            {
                if (!IsContainer(member.Value)) continue;
                place.Enter(member.Name);
                RequireUnique(member.Value, shared, place, where);
                place.Leave();
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in node.EnumerateArray())
            {
                if (IsContainer(item))
                {
                    place.Enter(index);
                    RequireUnique(item, shared, place, where);
                    place.Leave();
                }
                index++;
            }
        }
    }

    static bool IsContainer(JsonElement node) => node.ValueKind is JsonValueKind.Object or JsonValueKind.Array;

    // Match the serializer's case-insensitive lookup without rewriting input. Parsed documents have unique names.
    internal static bool TryGetProperty(JsonObject obj, string name, out JsonNode? value)
    {
        bool found = false;
        value = null;
        foreach (KeyValuePair<string, JsonNode?> member in obj)
        {
            if (!string.Equals(member.Key, name, StringComparison.OrdinalIgnoreCase)) continue;
            found = true;
            value = member.Value;
        }
        return found;
    }

    static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        foreach (JsonProperty member in obj.EnumerateObject())
            if (member.NameEquals(name) || string.Equals(member.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = member.Value;
                return true;
            }
        value = default;
        return false;
    }

    static void Check(JsonElement node, JsonObject schema, MapJsonPlace place, bool native, string where)
    {
        // Foliage has a closed codec for each storage form. It charges all counts before visiting nested records,
        // so let that codec validate this native block once rather than walking its untrusted arrays first.
        if (schema["$ref"]?.GetValue<string>() is "#/$defs/foliageInline" or "#/$defs/foliageStored") return;
        schema = Resolve(schema);
        if (node.ValueKind == JsonValueKind.Null)
        {
            if (native && !AllowsNull(schema)) throw Null(place, where);
            return;
        }
        CheckUnion(node, schema["oneOf"] as JsonArray, place, native, where);
        CheckUnion(node, schema["anyOf"] as JsonArray, place, native, where);
        if (node.ValueKind == JsonValueKind.Array && schema["items"] is JsonObject itemSchema) CheckItems(node, itemSchema, place, native, where);
        if (node.ValueKind != JsonValueKind.Object || schema["properties"] is not JsonObject properties) return;
        if (native && schema["required"] is JsonArray required)
        {
            foreach (JsonNode? member in required)
            {
                string name = member!.GetValue<string>();
                if (TryGetProperty(node, name, out _)) continue;
                string prose = place.Prose;
                place.Enter(name);
                throw new MapDocumentException(MapDocumentRefusal.SchemaMemberMissing, $"{where}{prose}: required native member '{name}' is missing.")
                { SourceName = where, FieldPath = place.FieldPath };
            }
        }
        bool closed = schema["additionalProperties"] is JsonValue closedValue &&
            closedValue.TryGetValue(out bool additional) && !additional;
        foreach (JsonProperty member in node.EnumerateObject())
        {
            string name = member.Name;
            if (TryGetProperty(properties, name, out JsonNode? declared) && declared is JsonObject memberSchema)
            {
                bool nativeMember = native || ((ReferenceEquals(schema, Schema) || ReferenceEquals(schema, Manifest)) && IsNativeBlock(name)) ||
                    string.Equals(name, "supportBinding", StringComparison.OrdinalIgnoreCase);
                place.Enter(name);
                Check(member.Value, memberSchema, place, nativeMember, where);
                place.Leave();
            }
            else if (closed)
            {
                string prose = place.Prose;
                place.Enter(name);
                throw new MapDocumentException(MapDocumentRefusal.SchemaMemberUnknown, $"{where}{prose}: unknown property '{name}'.")
                { SourceName = where, FieldPath = place.FieldPath };
            }
        }
    }

    static void CheckItems(JsonElement array, JsonObject itemSchema, MapJsonPlace place, bool native, string where)
    {
        // A plain value can only be wrong here by being null, and only in a native block.
        bool plain = !itemSchema.ContainsKey("$ref") && !itemSchema.ContainsKey("oneOf") && !itemSchema.ContainsKey("anyOf") &&
            !itemSchema.ContainsKey("properties") && !itemSchema.ContainsKey("items");
        if (plain && (!native || AllowsNull(itemSchema))) return;
        int index = 0;
        foreach (JsonElement item in array.EnumerateArray())
        {
            if (!plain || item.ValueKind == JsonValueKind.Null)
            {
                place.Enter(index);
                Check(item, itemSchema, place, native, where);
                place.Leave();
            }
            index++;
        }
    }

    static MapDocumentException Null(MapJsonPlace place, string where) =>
        new(MapDocumentRefusal.SchemaMemberNull, $"{where}{place.Prose}: native member must not be null.") { SourceName = where, FieldPath = place.FieldPath };

    // The first admitted alternative is checked, as released. When that alternative is an object shape, a later
    // admitted shape whose every const member matches is preferred, so payload and kind discriminants select their
    // own closed shape. A node no shape fully matches keeps the released first choice.
    static void CheckUnion(JsonElement node, JsonArray? alternatives, MapJsonPlace place, bool native, string where)
    {
        if (alternatives is null) return;
        JsonObject? first = null;
        JsonObject? matched = null;
        foreach (JsonNode? alternative in alternatives)
        {
            JsonObject candidate = Resolve(alternative!.AsObject());
            if (candidate["type"] is JsonValue type)
            {
                string name = type.GetValue<string>();
                if (name == "null" || (name == "array" && node.ValueKind != JsonValueKind.Array) ||
                    (name == "object" && node.ValueKind != JsonValueKind.Object)) continue;
            }
            if (candidate["properties"] is JsonObject fields)
            {
                if (node.ValueKind != JsonValueKind.Object) continue;
                JsonNode? expected = fields["type"]?["const"];
                if (expected is not null && !(TryGetProperty(node, "type", out JsonElement actual) && IsConstant(expected, actual))) continue;
                first ??= candidate;
                // A type-discriminated union admits exactly one alternative, so only an untyped shape compares consts.
                if (expected is null && ConstantsMatch(node, fields)) { matched = candidate; break; }
            }
            else
            {
                first ??= candidate;
                break;
            }
        }
        if (first is null) return;
        Check(node, first["properties"] is JsonObject ? matched ?? first : first, place, native, where);
    }

    static bool ConstantsMatch(JsonElement obj, JsonObject fields)
    {
        foreach (KeyValuePair<string, JsonNode?> field in fields)
        {
            if (field.Value is not JsonObject declared || declared["const"] is not { } expected) continue;
            if (!TryGetProperty(obj, field.Key, out JsonElement actual) || !IsConstant(expected, actual)) return false;
        }
        return true;
    }

    // Every const of the schemas is a plain value.
    static bool IsConstant(JsonNode expected, JsonElement actual) =>
        !IsContainer(actual) && actual.ValueKind != JsonValueKind.Null && JsonNode.DeepEquals(expected, JsonValue.Create(actual));

    static JsonObject Resolve(JsonObject schema)
    {
        if (schema["$ref"] is not JsonValue reference) return schema;
        string name = reference.GetValue<string>()["#/$defs/".Length..];
        return Schema["$defs"]![name]!.AsObject();
    }

    static bool AllowsNull(JsonObject schema)
    {
        if (schema["type"] is JsonArray types)
            foreach (JsonNode? type in types)
                if (type!.GetValue<string>() == "null") return true;
        return false;
    }

    static bool IsNativeBlock(string name) =>
        string.Equals(name, "playableBounds", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "nativeAssets", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "resolverIdentity", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "supportRecipe", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "surfaces", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "surfacePatches", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "surfaceStorage", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "water", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "foliage", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "prefabs", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "buildingIntent", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "nativeResourceTransforms", StringComparison.OrdinalIgnoreCase);
}
