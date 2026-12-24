using System;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    NativeHighlights? _packetHighlights;

    NativeHighlights? CapturePacketHighlights(int width, int height)
    {
        if (_silhouetteDraws.Count == 0 && _meshOutlineGroups.Count == 0) return null;
        var highlights = _packetHighlights ??= new();
        var (internalWidth, internalHeight) = (_currentFrameView.Width, _currentFrameView.Height);
        highlights.Begin(MathF.Log2(MathF.Max(internalWidth / (float)width, internalHeight / (float)height)));
        foreach (var draw in _silhouetteDraws)
            highlights.AddSilhouette(NativeSceneAssets.MeshKey(draw.Mesh), draw.World, draw.Color, draw.Width);
        foreach (var group in _meshOutlineGroups)
        {
            highlights.AddGroup(group.Color, group.WidthPixels, group.Occlusion);
            foreach (var part in group.Parts)
            {
                bool skinned = part.Kind == MeshOutlinePartKind.Skinned;
                highlights.AddPart(skinned, skinned ? NativeSceneAssets.SkinKey(part.SkinnedMesh) : NativeSceneAssets.MeshKey(part.Mesh),
                    part.World, part.Anchor, part.Dissolve, part.DissolveComplement);
            }
        }
        return highlights;
    }
}
