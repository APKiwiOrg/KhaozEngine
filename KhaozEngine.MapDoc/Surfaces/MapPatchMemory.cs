using System.Collections.Generic;

namespace KhaozEngine.MapDoc.Surfaces;

/// <summary>The semantic digest of a patch and the digest of its encoded bytes.</summary>
internal readonly record struct MapPatchPrint(string Semantic, string Payload);

/// <summary>The digests of the patches of a map that is edited. Each answer is checked against a copy of the content that it was computed from, so a changed patch is always computed again.</summary>
internal sealed class MapPatchMemory
{
    // The content before an edit and the content after it.
    const int Kept = 2;
    readonly Dictionary<MapPatchKey, Known> _known = new();
    int _edit;

    sealed class Known
    {
        internal readonly List<(MapSurfacePatch Content, MapPatchPrint Print)> Contents = new(Kept);
        internal int Edit;
    }

    /// <summary>An edit of the map starts, one that will be refused included. Forgets the patches that are not in the map and that the two edits before it did not ask for.</summary>
    internal void EditStarts(MapSurfaceSet map)
    {
        lock (_known)
        {
            _edit++;
            foreach (var (key, known) in _known)
                if (known.Edit < _edit - 2 && !map.Patches.ContainsKey(key)) _known.Remove(key);
        }
    }

    internal MapPatchPrint Of(MapSurfacePatch patch)
    {
        // A preparation with a budget pays for its own encoding, so its answer never depends on what was asked before.
        if (Scene.MapSceneAdmission.Current is not null) return MapSurfaceSemantics.Print(patch);
        lock (_known)
        {
            if (!_known.TryGetValue(patch.Key, out var known)) known = new();
            int found = known.Contents.FindIndex(entry => MapPatchContent.Same(entry.Content, patch));
            // Encoding comes first. It refuses an invalid patch, which cannot always be copied.
            MapPatchPrint print = found < 0 ? MapSurfaceSemantics.Print(patch) : known.Contents[found].Print;
            MapSurfacePatch content = found < 0 ? patch.Clone() : known.Contents[found].Content;
            if (found >= 0) known.Contents.RemoveAt(found);
            else if (known.Contents.Count == Kept) known.Contents.RemoveAt(Kept - 1);
            known.Contents.Insert(0, (content, print));
            known.Edit = _edit;
            _known[patch.Key] = known;
            return print;
        }
    }
}
