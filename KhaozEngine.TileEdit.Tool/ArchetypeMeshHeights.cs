using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld;

namespace KhaozEngine.TileEdit;

internal sealed class ArchetypeMeshHeights(string root)
{
    readonly GltfMeshResolver _paths = new(root);
    readonly Dictionary<string, (float? Height, string? Error)> _byPath = new(StringComparer.Ordinal);

    internal (float? Height, string? Error) Measure(string meshRef)
    {
        if (string.IsNullOrWhiteSpace(meshRef)) return (null, "the archetype names no meshRef.");

        string path;
        try { path = _paths.PathFor(meshRef); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (null, $"mesh '{meshRef}' does not name a usable path: {ex.Message}");
        }

        if (!_byPath.TryGetValue(path, out var result))
            _byPath[path] = result = ReadTop(path);
        return result.Error is null ? result : (null, $"mesh '{meshRef}' at '{path}' did not load ({result.Error}).");
    }

    static (float? Height, string? Error) ReadTop(string path)
    {
        if (!File.Exists(path)) return (null, "file not found");
        try
        {
            float top = float.MinValue;
            foreach (GltfMeshPart part in GltfLoader.LoadMaterialPartGeometry(path))
                foreach (ModelVertex vertex in part.Mesh.Vertices)
                    top = MathF.Max(top, vertex.Position.Y);
            return (top, null);
        }
        catch (Exception ex) when (ex is not ImageDecodeException { Status: ImageDecodeStatus.BackendUnavailable })
        {
            return (null, ex.Message);
        }
    }
}
