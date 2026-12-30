using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld;

namespace KhaozEngine.TileEdit;

internal sealed class ArchetypeMeshHeights(string root, Func<GltfExternalFileRequest, string?> allow)
{
    readonly Dictionary<string, (float? Height, string? Error)> _byPath = new(StringComparer.Ordinal);

    internal (float? Height, string? Error) Measure(string meshRef)
    {
        if (string.IsNullOrWhiteSpace(meshRef)) return (null, "the archetype names no meshRef.");

        string path;
        try { path = TileContentPath.Resolve(root, root, meshRef); }
        catch (TileWorldException ex) when (ex.Reason == TileWorldRefusal.WorldFilePathUnsafe)
        {
            return (null, $"mesh '{meshRef}': use a kitRoot that contains the model and a meshRef relative to it with forward slashes.");
        }
        catch (TileWorldException ex) when (ex.Reason == TileWorldRefusal.CatalogReadFailed)
        {
            return (null, TileEditContentPaths.MeshReadError(meshRef, ex));
        }

        if (!_byPath.TryGetValue(path, out var result))
            _byPath[path] = result = ReadTop(path);
        return result.Error is null ? result : (null, $"mesh '{meshRef}' at '{path}' did not load ({result.Error}).");
    }

    (float? Height, string? Error) ReadTop(string path)
    {
        if (!File.Exists(path)) return (null, "file not found");
        try
        {
            float top = float.MinValue;
            foreach (GltfMeshPart part in GltfLoader.LoadMaterialPartGeometry(path, allow))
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
