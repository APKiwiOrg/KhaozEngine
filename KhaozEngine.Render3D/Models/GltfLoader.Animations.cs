using System;
using System.Collections.Generic;

namespace KhaozEngine.Render3D;

public static partial class GltfLoader
{
    /// <summary>Read skeletal TRS clips in glTF order, keeping STEP keys and the value keys of cubic channels.</summary>
    public static IReadOnlyList<AnimationClip> LoadAnimations(string path)
    {
        using var document = NativeGltfDocument.OpenPath(path);
        return NativeGltfAnimations.Read(document);
    }

    /// <summary>Read skeletal TRS clips from a binary glTF with embedded resources.</summary>
    public static IReadOnlyList<AnimationClip> LoadAnimations(ReadOnlyMemory<byte> glb, string identity)
    {
        using var document = NativeGltfDocument.OpenBytes(glb, identity, requireEmbeddedImages: true);
        return NativeGltfAnimations.Read(document);
    }
}
