using System;
using System.Text.Json;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D;

internal static unsafe class GltfStrictMemory
{
    internal static long RetainedBytes(long corners, long indices, long pixels, int parts, int imageUses) =>
        checked(corners * sizeof(ModelVertex) + indices * sizeof(uint) + pixels * 4 +
            256L * parts + 24L * imageUses);

    internal static long ImportPeak(JsonElement root, int glbBytes, int jsonBytes, long tokens,
        long corners, long indices, int parts, long retained, long imageWorkspace, long imageScratch)
    {
        var meshes = root.GetProperty("meshes");
        long primitives = 0;
        foreach (var mesh in meshes.EnumerateArray())
            primitives += mesh.GetProperty("primitives").GetArrayLength();

        // Keep the snapshot, accessor facts, the image observations and the native document across the import.
        long snapshot = 1024L + glbBytes + Count(root, "accessors") * sizeof(GltfAccessorFact) + imageWorkspace;
        long document = snapshot + NativeDocumentBytes(root, jsonBytes, tokens, primitives);
        long opening = document + NativeJsonScratch(jsonBytes, tokens);
        long building = document + GeometryPlanBytes(root, meshes.GetArrayLength(), primitives) + GeometryScratch(corners, indices, parts) +
            RetainedBytes(corners, indices, 0, parts, 0);
        long surfaces = Count(root, "materials") * sizeof(khaoz_gltf_material) +
            Count(root, "images") * sizeof(khaoz_gltf_image);
        long surfaceScratch = Count(root, "materials") * sizeof(khaoz_gltf_material);
        long nativeResult = corners * (2L * sizeof(khaoz_gltf_vertex)) + indices * (2L * sizeof(uint)) +
            parts * (2L * (48 + sizeof(khaoz_gltf_part)));
        long decoding = document + nativeResult + surfaces + retained + Math.Max(surfaceScratch, imageScratch);
        return Math.Max(opening, Math.Max(building, decoding));
    }

    static long NativeJsonScratch(int jsonBytes, long tokens)
    {
        // yyjson starts at one 16-byte value per six bytes and reallocates by 1.5 with both blocks live.
        long yyjson = 16 * Math.Max(jsonBytes / 6L + 8, (tokens + 8) * 5 / 2);
        return 512 + 2L * jsonBytes + yyjson;
    }

    static long NativeDocumentBytes(JsonElement root, int jsonBytes, long tokens, long primitives)
    {
        // gltf_abi_layout.cpp refuses to compile when a native row outgrows its size here.
        // Retained strings and decoded data fit in the JSON byte count with string storage rounded up.
        // Two extra element slots during vector growth and the duplicate-member check fit in 24 bytes per token.
        long payload = 2L * jsonBytes + 24 * tokens;
        long materials = Count(root, "materials") * (3L * 144);
        long images = Count(root, "images") * (3L * 144 + 40);
        long accessors = Count(root, "accessors") * (3L * 144 + 128 + 80);
        long nodes = Count(root, "nodes") * (3L * 224 + 40);
        long buffers = Count(root, "buffers") * (3L * 48 + 32) + Count(root, "bufferViews") * (3L * 40 + 40);
        long surfaces = Count(root, "textures") * (3L * 40) + Count(root, "samplers") * (3L * 24);
        long scene = Count(root, "meshes") * (3L * 80) + Count(root, "scenes") * 3L * 24 +
            Count(root, "skins") * 3L * 72 + Count(root, "animations") * 3L * 72;
        return payload + materials + images + accessors + nodes + buffers + surfaces + scene + primitives * (3L * 56);
    }

    static long GeometryPlanBytes(JsonElement root, int meshes, long primitives)
    {
        long lookup = (Count(root, "materials") + 1) * sizeof(ulong);
        long nodes = Count(root, "nodes") * (136 + 104 + 3L * 8);
        long streams = Count(root, "accessors") * 24;
        long plans = primitives * (3L * 256 + 3L * 32 + 3L * sizeof(nint) + 128);
        return lookup + nodes + streams + plans + meshes * 64L;
    }

    static long GeometryScratch(long corners, long indices, int parts)
    {
        // The weld holds native vertices, tangent sums and flags, plus overlapping 8-byte hash slot tables.
        long weld = corners * (3L * sizeof(khaoz_gltf_vertex) + 3L * 28 + 6L * 8) + 64L * parts;
        long packed = corners * sizeof(khaoz_gltf_vertex) + indices * sizeof(uint);
        long partTables = parts * (4L * sizeof(khaoz_gltf_part) + 3L * (56 + 48 + 32) + 128);
        return checked(weld + packed + indices * (3L * sizeof(uint)) + partTables);
    }

    static long Count(JsonElement root, string name) =>
        root.TryGetProperty(name, out var table) ? table.GetArrayLength() : 0;
}
