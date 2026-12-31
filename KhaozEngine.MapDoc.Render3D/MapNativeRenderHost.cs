using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Scene;

namespace KhaozEngine.MapDoc.Render3D;

public interface IMapNativeRenderHost
{
    MapNativeRenderContext Resolve(MapDocument document, string documentPath, string styleId);
    /// <summary>The render policy of a style, or null for a host without one. A host that knows it without a capture answers here.</summary>
    MapRenderPolicy? ResolvePolicy(MapDocument document, string documentPath, string styleId) => Resolve(document, documentPath, styleId).RenderPolicy;
}
public sealed record MapNativeRenderContext(MapAssetClosure Closure, MapSceneSource Source,
    MapAssetExtentProofSet Extents, MapRenderPolicy RenderPolicy, MapCaptureLighting Lighting, string StyleId)
{
    public int PreviewWindowLimit { get; init; } = 256;
}
