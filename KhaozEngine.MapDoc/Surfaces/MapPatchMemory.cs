using System.Collections.Generic;

namespace KhaozEngine.MapDoc.Surfaces;

/// <summary>The semantic digest of a patch and the digest of its encoded bytes.</summary>
internal readonly record struct MapPatchPrint(string Semantic, string Payload);

/// <summary>The digests of the patches of a map that is edited. Each answer is checked against a copy of the content that it was computed from, so a changed patch is always computed again.</summary>
internal sealed class MapPatchMemory
{
    // The content before an edit and the content after it.
    const int Kept = 2;
    readonly Dictionary<MapPatchKey, List<(MapSurfacePatch Content, MapPatchPrint Print)>> _known = new();

    internal MapPatchPrint Of(MapSurfacePatch patch)
    {
        // A preparation with a budget pays for its own encoding, so its answer never depends on what was asked before.
        if (Scene.MapSceneAdmission.Current is not null) return MapSurfaceSemantics.Print(patch);
        lock (_known)
        {
            if (!_known.TryGetValue(patch.Key, out var known)) _known.Add(patch.Key, known = new(Kept));
            int found = known.FindIndex(entry => MapPatchContent.Same(entry.Content, patch));
            var entry = found < 0 ? (patch.Clone(), MapSurfaceSemantics.Print(patch)) : known[found];
            if (found >= 0) known.RemoveAt(found);
            else if (known.Count == Kept) known.RemoveAt(Kept - 1);
            known.Insert(0, entry);
            return entry.Item2;
        }
    }
}
