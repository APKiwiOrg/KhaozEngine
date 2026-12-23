using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_render_rigid_flags;

namespace KhaozEngine.Render3D.Internal;

/// <summary>The skinned rows of one packet and the composed bones they index, reused from frame to frame.</summary>
internal sealed class NativeSkinStream
{
    readonly List<khaoz_render_skinned_instance> _rows = new();
    readonly List<int> _bones = new();
    List<Matrix4x4> _composed = null!;

    internal int RowCount => _rows.Count;
    internal int BoneCount { get; private set; }
    internal khaoz_render_skinning_settings Settings { get; private set; }

    internal void Begin(List<Matrix4x4> composed, bool cpuSkinning)
    {
        _rows.Clear();
        _bones.Clear();
        BoneCount = 0;
        _composed = composed;
        Settings = new() { cpu_skinning = cpuSkinning ? 1u : 0u, fused_transforms = NativeFrameMath.FusedTransforms };
    }

    /// <summary>Adds one draw whose composed bones start at <paramref name="firstComposed"/> in the scene's list.</summary>
    internal void Add(in SkinnedSceneInstances.Instance draw, int firstComposed, int boneCount, bool mainPassCulled,
        bool skipMotionWrite)
    {
        khaoz_render_rigid_flags flags = 0;
        if (draw.CastsShadows) flags |= KHAOZ_RENDER_RIGID_CASTS_SHADOWS;
        if (draw.ShadowOnly) flags |= KHAOZ_RENDER_RIGID_SHADOW_ONLY;
        if (draw.InvertShadowDissolve) flags |= KHAOZ_RENDER_RIGID_INVERT_SHADOW_DISSOLVE;
        if (mainPassCulled) flags |= KHAOZ_RENDER_RIGID_MAIN_PASS_CULLED;
        if (skipMotionWrite) flags |= KHAOZ_RENDER_RIGID_SKIP_MOTION_WRITE;
        var row = new khaoz_render_skinned_instance
        {
            mesh_key = NativeSceneAssets.SkinKey(draw.Mesh),
            motion_key = draw.Motion.Value,
            specular = draw.Material.Specular,
            shininess = draw.Material.Shininess,
            dissolve = draw.DissolveThreshold,
            dissolve_edge_width = draw.DissolveEdgeWidth,
            dissolve_complement = draw.DissolveComplement,
            flags = (uint)flags,
            first_bone = (uint)BoneCount,
            bone_count = (uint)boneCount,
        };
        MemoryMarshal.Write(MemoryMarshal.AsBytes((Span<float>)row.transform), in draw.World);
        draw.Tint.CopyTo(row.tint);
        draw.Material.Emissive.ToVector4().CopyTo(row.emissive);
        draw.DissolveEdge.CopyTo(row.dissolve_edge_color);
        _rows.Add(row);
        _bones.Add(firstComposed);
        BoneCount = checked(BoneCount + boneCount);
    }

    internal void WriteRows(Span<byte> bytes) => MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_rows)).CopyTo(bytes);

    internal void WriteBones(Span<byte> bytes)
    {
        var palette = MemoryMarshal.Cast<byte, Matrix4x4>(bytes);
        var composed = CollectionsMarshal.AsSpan(_composed);
        for (int i = 0; i < _rows.Count; i++)
        {
            int count = (int)_rows[i].bone_count;
            composed.Slice(_bones[i], count).CopyTo(palette.Slice((int)_rows[i].first_bone, count));
        }
    }
}
