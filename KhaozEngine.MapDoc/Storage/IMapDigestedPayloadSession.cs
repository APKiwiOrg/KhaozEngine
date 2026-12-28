using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>An engine source's session, which vouches for the copies it made. A foreign session cannot implement it.</summary>
internal interface IMapDigestedPayloadSession
{
    /// <summary>The digest of a payload that this session copied for this caller, once. Null for any other object.</summary>
    string? TakeDigest(MapSurfacePatch payload);
}

internal static class MapAcquisitionPayloadDigests
{
    internal static string? Vouched(IMapSurfaceAcquisitionSession session, MapPatchRead read) =>
        read.Patch is { } payload && session is IMapDigestedPayloadSession engine ? engine.TakeDigest(payload) : null;
}
