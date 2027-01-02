using System.Runtime.CompilerServices;

namespace KhaozEngine.MapDoc.Surfaces;

/// <summary>Digests of patch objects that their one owner never changes, found by object identity.</summary>
internal sealed class MapPatchDigests(MapPatchMemory? memory = null)
{
    readonly ConditionalWeakTable<MapSurfacePatch, string> _digests = new();

    internal string Of(MapSurfacePatch owned) => memory is null
        ? _digests.GetValue(owned, static patch => MapSurfaceSemantics.PatchDigest(patch))
        : _digests.GetValue(owned, patch => memory.Of(patch).Semantic);
    internal string? Find(MapSurfacePatch owned) => _digests.TryGetValue(owned, out string? digest) ? digest : null;
    /// <summary>Only for a copy that nobody else could reach since the digest's owner made it.</summary>
    internal void Carry(MapSurfacePatch copy, string digest) => _digests.AddOrUpdate(copy, digest);
    internal string? Take(MapSurfacePatch copy)
    {
        string? digest = Find(copy);
        if (digest is not null) _digests.Remove(copy);
        return digest;
    }
}
