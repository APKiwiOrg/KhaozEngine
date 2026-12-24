using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    NativeHighlights? _packetHighlights;

    NativeHighlights? CapturePacketHighlights()
    {
        if (_silhouetteDraws.Count == 0) return null;
        var highlights = _packetHighlights ??= new();
        highlights.Begin();
        foreach (var draw in _silhouetteDraws)
            highlights.AddSilhouette(NativeSceneAssets.MeshKey(draw.Mesh), draw.World, draw.Color, draw.Width);
        return highlights;
    }
}
