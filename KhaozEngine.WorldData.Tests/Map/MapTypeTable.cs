using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>The serializer's own view of every type the root of a map can hold, as rows of the native table.</summary>
internal sealed class MapTypeTable
{
    readonly JsonSerializerOptions _options;
    readonly JsonSerializerOptions _defaults;
    readonly MapDocRegistry _registry = MapDocRegistry.CreateDefault();
    readonly List<Type> _types = [];
    readonly List<Type> _enums = [];
    readonly List<(string Kind, int Reference)> _values = [];
    readonly StringBuilder _members = new();
    readonly StringBuilder _unions = new();

    MapTypeTable()
    {
        _options = MapDocumentFile.CreateCompactOptions(_registry);
        _options.MakeReadOnly(populateMissingResolver: true);
        // C# cannot write the lattice unit or patch key of a member a file leaves out, and the schema refuses such a file.
        _defaults = new JsonSerializerOptions(_options)
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver().WithAddedModifier(static info =>
            {
                foreach (JsonPropertyInfo property in info.Properties)
                    if (property.PropertyType == typeof(MapRational) || property.PropertyType == typeof(MapPatchKey))
                        property.ShouldSerialize = static (_, _) => false;
            }),
        };
    }

    internal static string Write()
    {
        var table = new MapTypeTable();
        table.TypeIndex(typeof(MapDocument));
        // Types found while writing members are appended, so the loop reaches them too.
        for (int index = 0; index < table._types.Count; index++) table.WriteMembers(index);
        return table.Text();
    }

    int TypeIndex(Type type)
    {
        int index = _types.IndexOf(type);
        if (index >= 0) return index;
        _types.Add(type);
        return _types.Count - 1;
    }

    int ValueIndex(string kind, int reference = 0)
    {
        int index = _values.IndexOf((kind, reference));
        if (index >= 0) return index;
        _values.Add((kind, reference));
        return _values.Count - 1;
    }

    void WriteMembers(int typeIndex)
    {
        Type type = _types[typeIndex];
        // What C# holds for members that a file leaves out, as C# then writes it.
        object instance = JsonSerializer.Deserialize("{}", type, _options)!;
        JsonObject written = JsonSerializer.SerializeToNode(instance, type, _defaults)!.AsObject();
        foreach (JsonPropertyInfo property in _options.GetTypeInfo(type).Properties)
        {
            if (property.Get is null && property.Set is null) continue;
            string fallback = written.TryGetPropertyValue(property.Name, out JsonNode? node)
                ? node?.ToJsonString(_options) ?? "null" : "";
            _members.Append(CultureInfo.InvariantCulture,
                $"KHAOZ_MAP_MEMBER({typeIndex}, {Literal(property.Name)}, {Value(property)}, {Literal(fallback)}, {Omission(property)})\n");
        }
    }

    static string Omission(JsonPropertyInfo property)
    {
        var ignore = property.AttributeProvider?.GetCustomAttributes(typeof(JsonIgnoreAttribute), inherit: true)
            .Cast<JsonIgnoreAttribute>().SingleOrDefault();
        if (ignore?.Condition == JsonIgnoreCondition.WhenWritingDefault) return "when_default";
        return !property.PropertyType.IsValueType || Nullable.GetUnderlyingType(property.PropertyType) is not null
            ? "when_null" : "never";
    }

    int Value(JsonPropertyInfo property)
    {
        Type? converter = property.AttributeProvider?.GetCustomAttributes(typeof(JsonConverterAttribute), inherit: true)
            .Cast<JsonConverterAttribute>().SingleOrDefault()?.ConverterType;
        if (converter == typeof(MapNumericIdJsonConverter)) return ValueIndex("numeric_id");
        if (converter == typeof(MapNullableNumericIdJsonConverter))
            return ValueIndex("optional", ValueIndex("positive_numeric_id"));
        return Value(property.PropertyType);
    }

    int Value(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } inner) return ValueIndex("optional", Value(inner));
        if (type == typeof(float)) return ValueIndex("binary32");
        if (type == typeof(double)) return ValueIndex("binary64");
        if (type == typeof(int)) return ValueIndex("int32");
        if (type == typeof(long)) return ValueIndex("int64");
        if (type == typeof(bool)) return ValueIndex("boolean");
        if (type == typeof(string)) return ValueIndex("text");
        if (type.IsEnum)
        {
            if (!_enums.Contains(type)) _enums.Add(type);
            return ValueIndex("enumeration", _enums.IndexOf(type));
        }
        if (type == typeof(MapFeature)) return Features();
        if (type == typeof(MapShapeDoc)) return Shapes();
        if (type == typeof(MapRational)) return ValueIndex("rational");
        if (type == typeof(MapPatchKey)) return ValueIndex("patch_key");
        if (type == typeof(MapTerrainOverrides)) return ValueIndex("terrain_overrides");
        if (type == typeof(List<MapSurfacePatch>)) return ValueIndex("surface_patches");
        if (type == typeof(MapWaterSet) || type == typeof(MapPrefabSet) || type == typeof(MapBuildingIntent) ||
            type == typeof(IReadOnlyList<MapStandaloneResourceTransform>) || type == typeof(MapFoliageSet))
            return ValueIndex("block");
        JsonTypeInfo info = _options.GetTypeInfo(type);
        if (info.Kind == JsonTypeInfoKind.Enumerable) return ValueIndex("list", Value(info.ElementType!));
        Assert(info.Kind == JsonTypeInfoKind.Object, type);
        return ValueIndex("object", TypeIndex(type));
    }

    int Features()
    {
        if (_values.Any(v => v.Kind == "feature")) return ValueIndex("feature");
        foreach (string name in _registry.FeatureTypes)
        {
            Assert(_registry.TryGetFeatureDocType(name, out Type type), typeof(MapFeature));
            _unions.Append(CultureInfo.InvariantCulture, $"KHAOZ_MAP_FEATURE({Literal(name)}, {TypeIndex(type)})\n");
        }
        return ValueIndex("feature");
    }

    int Shapes()
    {
        if (_values.Any(v => v.Kind == "shape")) return ValueIndex("shape");
        JsonPolymorphismOptions shapes = _options.GetTypeInfo(typeof(MapShapeDoc)).PolymorphismOptions!;
        foreach (JsonDerivedType shape in shapes.DerivedTypes)
            _unions.Append(CultureInfo.InvariantCulture,
                $"KHAOZ_MAP_SHAPE({Literal((string)shape.TypeDiscriminator!)}, {TypeIndex(shape.DerivedType)})\n");
        return ValueIndex("shape");
    }

    static void Assert(bool holds, Type type)
    {
        if (!holds) throw new InvalidOperationException($"The native map type table has no kind for {type}.");
    }

    static string Literal(string text)
    {
        var literal = new StringBuilder("\"");
        foreach (char unit in text)
        {
            Assert(unit is >= ' ' and < '\u007f', typeof(string));
            if (unit is '"' or '\\') literal.Append('\\');
            literal.Append(unit);
        }
        return literal.Append('"').ToString();
    }

    static readonly string[] Rows =
    [
        "ENUM(index, name, minimum, maximum)", "ENUM_NAME(index, name, value)", "TYPE(index, name)",
        "VALUE(index, form, reference)", "MEMBER(type, name, value, fallback, omit)", "FEATURE(name, type)",
        "SHAPE(name, type)",
    ];

    string Text()
    {
        var text = new StringBuilder("// Written by MapTypeTableTests from the C# serializer. Do not edit.\n");
        // A reader of the table defines only the rows it wants.
        foreach (string row in Rows)
        {
            string name = "KHAOZ_MAP_" + row[..row.IndexOf('(', StringComparison.Ordinal)];
            text.Append(CultureInfo.InvariantCulture, $"#ifndef {name}\n#define KHAOZ_MAP_{row}\n#endif\n");
        }
        for (int index = 0; index < _enums.Count; index++)
        {
            Type type = _enums[index];
            Type underlying = Enum.GetUnderlyingType(type);
            long minimum = Convert.ToInt64(underlying.GetField("MinValue", BindingFlags.Public | BindingFlags.Static)!.GetValue(null), CultureInfo.InvariantCulture);
            long maximum = Convert.ToInt64(underlying.GetField("MaxValue", BindingFlags.Public | BindingFlags.Static)!.GetValue(null), CultureInfo.InvariantCulture);
            Assert(minimum > long.MinValue, type);
            text.Append(CultureInfo.InvariantCulture, $"KHAOZ_MAP_ENUM({index}, {type.Name}, {minimum}, {maximum})\n");
            foreach (string name in Enum.GetNames(type))
                text.Append(CultureInfo.InvariantCulture,
                    $"KHAOZ_MAP_ENUM_NAME({index}, {Literal(name)}, {Convert.ToInt64(Enum.Parse(type, name), CultureInfo.InvariantCulture)})\n");
        }
        for (int index = 0; index < _types.Count; index++)
            text.Append(CultureInfo.InvariantCulture, $"KHAOZ_MAP_TYPE({index}, {_types[index].Name})\n");
        for (int index = 0; index < _values.Count; index++)
            text.Append(CultureInfo.InvariantCulture, $"KHAOZ_MAP_VALUE({index}, {_values[index].Kind}, {_values[index].Reference})\n");
        text.Append(_members).Append(_unions);
        foreach (string row in Rows)
            text.Append(CultureInfo.InvariantCulture, $"#undef KHAOZ_MAP_{row[..row.IndexOf('(', StringComparison.Ordinal)]}\n");
        return text.ToString();
    }
}
