using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using static KhaozEngine.Native.Interop.khaoz_render_outline_occlusion;
using static KhaozEngine.Native.Interop.khaoz_render_outline_part_kind;
using static KhaozEngine.Native.Interop.khaoz_render_rigid_flags;

namespace KhaozEngine.Render3D.Internal;

/// <summary>The silhouette and target outline rows of one packet, reused from frame to frame.</summary>
internal sealed class NativeHighlights
{
    readonly List<khaoz_render_silhouette> _silhouettes = new();
    readonly List<khaoz_render_outline_group> _groups = new();
    readonly List<khaoz_render_outline_part> _parts = new();
    List<Matrix4x4> _outlineBones = null!;
    float _internalToDisplayLog2;

    internal ReadOnlySpan<khaoz_render_silhouette> Silhouettes => CollectionsMarshal.AsSpan(_silhouettes);
    internal ReadOnlySpan<khaoz_render_outline_group> Groups => CollectionsMarshal.AsSpan(_groups);
    internal ReadOnlySpan<khaoz_render_outline_part> Parts => CollectionsMarshal.AsSpan(_parts);

    /// <summary>The composed bones that the skinned parts index.</summary>
    internal ReadOnlySpan<Matrix4x4> Bones => CollectionsMarshal.AsSpan(_outlineBones);

    internal bool HasSkinnedPart { get; private set; }

    /// <summary>Starts a packet, with the base 2 logarithm of how far the internal image exceeds the displayed one.</summary>
    internal void Begin(float internalToDisplayLog2, List<Matrix4x4> outlineBones)
    {
        _outlineBones = outlineBones;
        HasSkinnedPart = false;
        _silhouettes.Clear();
        _groups.Clear();
        _parts.Clear();
        _internalToDisplayLog2 = internalToDisplayLog2;
    }

    internal void AddSilhouette(ulong meshKey, in Matrix4x4 world, Color color, float width, bool cutInsideInteriors)
    {
        var row = new khaoz_render_silhouette { mesh_key = meshKey, width = width, flags = CutFlag(cutInsideInteriors) };
        Write(row.transform, in world);
        color.ToVector4().CopyTo(row.color);
        _silhouettes.Add(row);
    }

    /// <summary>Starts a group that holds the parts added after it.</summary>
    internal void AddGroup(Color color, float widthPixels, MeshOutlineOcclusion occlusion)
    {
        var row = new khaoz_render_outline_group
        {
            width = widthPixels,
            occlusion = (uint)(occlusion == MeshOutlineOcclusion.SceneDepth
                ? KHAOZ_RENDER_OUTLINE_SCENE_DEPTH : KHAOZ_RENDER_OUTLINE_NOT_OCCLUDED),
            first_part = (uint)_parts.Count,
            internal_to_display_log2 = _internalToDisplayLog2,
        };
        color.ToVector4().CopyTo(row.color);
        _groups.Add(row);
    }

    internal void AddRigidPart(ulong meshKey, in Matrix4x4 world, RenderAnchor? anchor, float dissolve, bool complement,
        bool cutInsideInteriors)
    {
        RenderAnchor at = anchor.GetValueOrDefault();
        AddPart(new khaoz_render_outline_part
        {
            mesh_key = meshKey,
            anchor_x = at.X,
            anchor_y = at.Y,
            anchor_z = at.Z,
            kind = (uint)KHAOZ_RENDER_OUTLINE_RIGID,
            flags = (anchor.HasValue ? (uint)KHAOZ_RENDER_RIGID_ANCHORED : 0) | CutFlag(cutInsideInteriors),
        }, in world, dissolve, complement);
    }

    internal void AddSkinnedPart(ulong meshKey, in Matrix4x4 world, int firstBone, int boneCount, float dissolve, bool complement)
    {
        AddPart(new khaoz_render_outline_part
        {
            mesh_key = meshKey,
            kind = (uint)KHAOZ_RENDER_OUTLINE_SKINNED,
            first_bone = (uint)firstBone,
            bone_count = (uint)boneCount,
        }, in world, dissolve, complement);
        HasSkinnedPart = true;
    }

    void AddPart(khaoz_render_outline_part row, in Matrix4x4 world, float dissolve, bool complement)
    {
        row.dissolve = dissolve;
        row.dissolve_complement = complement ? 1f : 0f;
        Write(row.transform, in world);
        _parts.Add(row);
        CollectionsMarshal.AsSpan(_groups)[^1].part_count++;
    }

    static uint CutFlag(bool cutInsideInteriors) =>
        cutInsideInteriors ? (uint)KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS : 0;

    static void Write(Span<float> target, in Matrix4x4 value) => MemoryMarshal.Write(MemoryMarshal.AsBytes(target), in value);
}
