using System.Collections.Generic;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Render3D;

/// <summary>Admits each seam against the source geometry envelope computed for its patches.</summary>
internal sealed class MapTerrainSeamValidation(MapScopedSurfaces view, MapSceneAdmission admission, MapBoundarySources sources)
{
    readonly Dictionary<MapPatchKey, long> _patchBytes = new();

    internal bool IsValid(MapSurfaceSeam seam)
    {
        using var workspace = admission.Workspace();
        long bytes = checked(4096L + PatchBytes(seam.First.Patch) + PatchBytes(seam.Second.Patch) +
            512L * seam.Pairs.Count);
        admission.BeforeGeometry(bytes, workspace);
        return MapSeamValidator.Validate(seam, view, null, sources).Count == 0;
    }

    long PatchBytes(MapPatchKey key)
    {
        if (!_patchBytes.TryGetValue(key, out long bytes))
            _patchBytes.Add(key, bytes = CountPatchBytes(key));
        return bytes;
    }

    long CountPatchBytes(MapPatchKey key)
    {
        if (!view.TryAcquiredPatch(key, out var patch, out var status) || status != MapPatchStatus.Present || patch is null) return 0;
        long vertices = checked(((long)patch.Width + 1) * (patch.Depth + 1));
        for (int z = 0; z < patch.Depth; z++)
            for (int x = 0; x < patch.Width; x++)
                if (patch.IsPresent(x, z)) vertices = checked(vertices + 4);
        foreach (var edge in patch.EdgeSubdivisions) vertices = checked(vertices + edge.Segments - 1);
        // At most four legacy midpoints per present cell, plus every authored subdivision vertex.
        // The envelope covers growing source/edge dictionaries, pair sets and local-validation scratch.
        return checked(16L * patch.Cells.Length + 512L * vertices +
            128L * (patch.CornerDependencies.Count + patch.EdgeSubdivisions.Count));
    }
}
