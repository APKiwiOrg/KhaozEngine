using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;

namespace KhaozEngine.Render3D.Internal;

/// <summary>The silhouette rows of one packet, reused from frame to frame.</summary>
internal sealed class NativeHighlights
{
    readonly List<khaoz_render_silhouette> _silhouettes = new();

    internal ReadOnlySpan<khaoz_render_silhouette> Silhouettes => CollectionsMarshal.AsSpan(_silhouettes);

    internal void Begin() => _silhouettes.Clear();

    internal void AddSilhouette(ulong meshKey, in Matrix4x4 world, Color color, float width)
    {
        var row = new khaoz_render_silhouette { mesh_key = meshKey, width = width };
        Write(row.transform, in world);
        color.ToVector4().CopyTo(row.color);
        _silhouettes.Add(row);
    }

    static void Write(Span<float> target, in Matrix4x4 value) => MemoryMarshal.Write(MemoryMarshal.AsBytes(target), in value);
}
