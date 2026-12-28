using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>The parts of the map schemas that the closed member check reads, with every reference resolved.</summary>
internal sealed class MapSchemaTable
{
    readonly JsonObject _definitions;
    readonly Dictionary<JsonObject, int> _nodes = new(ReferenceEqualityComparer.Instance);
    readonly StringBuilder _rows = new();
    int _count;
    int _constants;

    MapSchemaTable(JsonObject monolithic) => _definitions = monolithic["$defs"]!.AsObject();

    internal static string Write()
    {
        JsonObject monolithic = JsonNode.Parse(MapDocumentSchema.GetJson())!.AsObject();
        JsonObject manifest = JsonNode.Parse(MapDocumentSchema.GetManifestJson())!.AsObject();
        var table = new MapSchemaTable(monolithic);
        int skipped = table._count++;
        table.Row($"KHAOZ_SCHEMA_NODE({skipped}, skip, any, -1, -1)");
        int document = table.Node(monolithic);
        int stored = table.Node(manifest);
        table.Row($"KHAOZ_SCHEMA_ROOTS({document}, {stored})");
        return table.Text();
    }

    void Row(FormattableString row) => _rows.Append(row.ToString(CultureInfo.InvariantCulture)).Append('\n');

    // The check resolves one reference and reads definitions of the monolithic schema, also for the manifest.
    JsonObject Resolve(JsonObject schema) => schema["$ref"] is { } reference
        ? _definitions[reference.GetValue<string>()["#/$defs/".Length..]]!.AsObject()
        : schema;

    int Child(JsonObject schema)
    {
        // Foliage has a codec of its own, so the check stops at its reference.
        if (schema["$ref"]?.GetValue<string>() is "#/$defs/foliageInline" or "#/$defs/foliageStored") return 0;
        return Node(Resolve(schema));
    }

    int Node(JsonObject schema)
    {
        if (_nodes.TryGetValue(schema, out int known)) return known;
        int index = _count++;
        _nodes.Add(schema, index);

        var flags = new List<string>();
        if (schema["additionalProperties"] is JsonValue closed && closed.TryGetValue(out bool additional) && !additional)
            flags.Add("closed");
        if (schema["type"] is JsonArray types && types.Any(t => t!.GetValue<string>() == "null")) flags.Add("nullable");
        if (schema["properties"] is JsonObject) flags.Add("properties");
        string filter = schema["type"] is JsonValue single ? single.GetValue<string>() switch
        {
            "null" => "null_type",
            "array" => "array",
            "object" => "object",
            _ => "any",
        } : "any";
        int items = schema["items"] is JsonObject element ? Child(element) : -1;
        int constant = schema["const"] is { } value ? Constant(value) : -1;
        Row($"KHAOZ_SCHEMA_NODE({index}, {(flags.Count == 0 ? "none" : string.Join(" | ", flags))}, {filter}, {items}, {constant})");

        if (schema["properties"] is JsonObject properties)
            foreach ((string name, JsonNode? member) in properties)
                Row($"KHAOZ_SCHEMA_PROPERTY({index}, {Literal(name)}, {Child(member!.AsObject())})");
        if (schema["required"] is JsonArray required)
            foreach (JsonNode? name in required)
                Row($"KHAOZ_SCHEMA_REQUIRED({index}, {Literal(name!.GetValue<string>())})");
        if (schema["oneOf"] is JsonArray one)
            foreach (JsonNode? alternative in one)
                Row($"KHAOZ_SCHEMA_ONE_OF({index}, {Node(Resolve(alternative!.AsObject()))})");
        if (schema["anyOf"] is JsonArray any)
            foreach (JsonNode? alternative in any)
                Row($"KHAOZ_SCHEMA_ANY_OF({index}, {Node(Resolve(alternative!.AsObject()))})");
        return index;
    }

    int Constant(JsonNode value)
    {
        string kind = value.GetValueKind() switch
        {
            JsonValueKind.String => "string",
            JsonValueKind.Number => "number",
            _ => throw new InvalidOperationException("The native schema table holds text and number constants only."),
        };
        string text = kind == "string" ? value.GetValue<string>() : value.ToJsonString();
        Row($"KHAOZ_SCHEMA_CONSTANT({_constants}, {kind}, {Literal(text)})");
        return _constants++;
    }

    static string Literal(string text)
    {
        var literal = new StringBuilder("\"");
        foreach (char unit in text)
        {
            if (unit is < ' ' or >= '\u007f')
                throw new InvalidOperationException("The native schema table holds ASCII names only.");
            if (unit is '"' or '\\') literal.Append('\\');
            literal.Append(unit);
        }
        return literal.Append('"').ToString();
    }

    static readonly string[] Rows =
    [
        "NODE(index, flags, filter, items, constant)", "PROPERTY(node, name, child)", "REQUIRED(node, name)",
        "ONE_OF(node, child)", "ANY_OF(node, child)", "CONSTANT(index, kind, text)", "ROOTS(document, manifest)",
    ];

    string Text()
    {
        var text = new StringBuilder("// Written by MapTypeTableTests from the C# map schemas. Do not edit.\n");
        foreach (string row in Rows)
        {
            string name = "KHAOZ_SCHEMA_" + row[..row.IndexOf('(', StringComparison.Ordinal)];
            text.Append(CultureInfo.InvariantCulture, $"#ifndef {name}\n#define KHAOZ_SCHEMA_{row}\n#endif\n");
        }
        text.Append(_rows);
        foreach (string row in Rows)
            text.Append(CultureInfo.InvariantCulture, $"#undef KHAOZ_SCHEMA_{row[..row.IndexOf('(', StringComparison.Ordinal)]}\n");
        return text.ToString();
    }
}
