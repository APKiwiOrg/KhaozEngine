using System;
using System.Text.Json;

namespace KhaozEngine.Render3D;

internal sealed class GltfStrictTables
{
    internal const int MaxRows = 65_536;

    internal readonly JsonElement[] Accessors, Views, Buffers, Meshes, Nodes, Materials, Textures, Images;

    internal GltfStrictTables(JsonElement root)
    {
        var accessors = Table(root, "accessors", required: true);
        var views = Table(root, "bufferViews", required: true);
        var buffers = Table(root, "buffers", required: true);
        var meshes = Table(root, "meshes", required: true);
        var nodes = Table(root, "nodes");
        var materials = Table(root, "materials");
        var textures = Table(root, "textures");
        var images = Table(root, "images");
        Accessors = Copy(accessors);
        Views = Copy(views);
        Buffers = Copy(buffers);
        Meshes = Copy(meshes);
        Nodes = Copy(nodes);
        Materials = Copy(materials);
        Textures = Copy(textures);
        Images = Copy(images);
    }

    static JsonElement Table(JsonElement root, string name, bool required = false)
    {
        if (!root.TryGetProperty(name, out var table))
            return required ? throw GltfDecodeAdmission.Invalid($"Missing glTF table '{name}'.") : default;
        int count = table.GetArrayLength();
        if (count > MaxRows)
            throw GltfDecodeAdmission.Refused("MaxTableEntries", count, MaxRows);
        return table;
    }

    static JsonElement[] Copy(JsonElement table)
    {
        if (table.ValueKind == JsonValueKind.Undefined) return [];
        var rows = new JsonElement[table.GetArrayLength()];
        int index = 0;
        foreach (var row in table.EnumerateArray()) rows[index++] = row;
        return rows;
    }

    internal static int Index(int index, int count)
    {
        if ((uint)index >= (uint)count)
            throw GltfDecodeAdmission.Invalid("A glTF reference is outside its table.");
        return index;
    }

    internal static int OptionalIndex(JsonElement row, string property, int count) =>
        row.TryGetProperty(property, out var value) ? Index(value.GetInt32(), count) : -1;
}
