using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_render_rigid_flags;

namespace KhaozEngine.Render3D.Internal;

/// <summary>The rigid rows of one packet block, taken from the draw queue or from draws made for the packet.</summary>
internal readonly ref struct NativeRigidRows
{
    private readonly ReadOnlySpan<SceneInstances.Instance> _queued;
    private readonly NativeRigidVisibility _visibility;
    private readonly NativeInactiveMotionRows _inactiveMotion;
    private readonly ReadOnlySpan<NativeRigidDraw> _draws;

    internal NativeRigidRows(ReadOnlySpan<SceneInstances.Instance> queued, NativeRigidVisibility visibility,
        NativeInactiveMotionRows inactiveMotion)
    {
        _queued = queued;
        _visibility = visibility;
        _inactiveMotion = inactiveMotion;
    }

    internal NativeRigidRows(ReadOnlySpan<NativeRigidDraw> draws) => _draws = draws;

    internal int Count => _queued.Length + _draws.Length;

    internal void Write(Span<byte> bytes)
    {
        var packed = MemoryMarshal.Cast<byte, khaoz_render_rigid_instance>(bytes);
        for (int i = 0; i < _queued.Length; i++)
        {
            ref readonly var row = ref _queued[i];
            bool earlyCulled = !_visibility.Retained.IsEmpty && !_visibility.Retained[i];
            khaoz_render_rigid_flags flags = 0;
            if (earlyCulled) flags = KHAOZ_RENDER_RIGID_EARLY_CULLED;
            else if (!row.ShadowOnly && !_visibility.MainPass.IsEmpty && !_visibility.MainPass[i])
                flags = KHAOZ_RENDER_RIGID_MAIN_PASS_CULLED;
            if (!row.Motion.IsNone && !row.ShadowOnly && _inactiveMotion.Contains(i)) flags |= KHAOZ_RENDER_RIGID_SKIP_MOTION_WRITE;

            ulong meshKey = NativeSceneAssets.MeshKey(row.Mesh);
            if (row.Anchored is { } anchored) Pack(out packed[i], meshKey, in row, anchored.Local, anchored.Anchor, flags);
            else Pack(out packed[i], meshKey, in row, row.World, null, flags);
        }
        for (int i = 0; i < _draws.Length; i++)
        {
            ref readonly var draw = ref _draws[i];
            khaoz_render_rigid_flags flags = 0;
            if (draw.EarlyCulled) flags |= KHAOZ_RENDER_RIGID_EARLY_CULLED;
            if (draw.MainPassCulled) flags |= KHAOZ_RENDER_RIGID_MAIN_PASS_CULLED;
            if (draw.SkipMotionWrite) flags |= KHAOZ_RENDER_RIGID_SKIP_MOTION_WRITE;
            Pack(out packed[i], draw.MeshKey, new SceneInstances.Instance(draw.Draw), draw.Draw.World, draw.Anchor, flags);
        }
    }

    private static void Pack(out khaoz_render_rigid_instance packed, ulong meshKey, in SceneInstances.Instance row,
        in Matrix4x4 world, RenderAnchor? anchor, khaoz_render_rigid_flags flags)
    {
        if (anchor.HasValue) flags |= KHAOZ_RENDER_RIGID_ANCHORED;
        if (row.CastsShadows) flags |= KHAOZ_RENDER_RIGID_CASTS_SHADOWS;
        if (row.ShadowOnly) flags |= KHAOZ_RENDER_RIGID_SHADOW_ONLY;
        if (row.InvertShadowDissolve) flags |= KHAOZ_RENDER_RIGID_INVERT_SHADOW_DISSOLVE;
        if (row.ShadowMobility == ShadowCasterMobility.Dynamic) flags |= KHAOZ_RENDER_RIGID_DYNAMIC_SHADOW;
        if (row.CutInsideInteriors) flags |= KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS;

        RenderAnchor origin = anchor.GetValueOrDefault();
        Material material = row.Material;
        packed = default;
        packed.mesh_key = meshKey;
        packed.motion_key = row.Motion.Value;
        packed.anchor_x = origin.X;
        packed.anchor_y = origin.Y;
        packed.anchor_z = origin.Z;
        packed.specular = material.Specular;
        packed.shininess = material.Shininess;
        packed.dissolve = row.DissolveThreshold;
        packed.dissolve_edge_width = row.DissolveEdgeWidth;
        packed.dissolve_complement = row.DissolveComplement;
        packed.flags = (uint)flags;
        NativeFramePacketBlocks.WriteFloats(packed.transform, in world);
        NativeFramePacketBlocks.WriteFloats(packed.tint, row.Tint.ToVector4());
        NativeFramePacketBlocks.WriteFloats(packed.emissive, material.Emissive.ToVector4());
        NativeFramePacketBlocks.WriteFloats(packed.dissolve_edge_color, row.DissolveEdge);
    }
}
