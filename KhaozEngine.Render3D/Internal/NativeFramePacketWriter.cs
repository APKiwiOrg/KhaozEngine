using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using static KhaozEngine.Native.Interop.khaoz_render_block_kind;
using static KhaozEngine.Native.Interop.khaoz_render_rigid_flags;

namespace KhaozEngine.Render3D.Internal;

internal readonly record struct NativeFrameViewInputs(int ViewportX, int ViewportY, int ViewportWidth, int ViewportHeight,
    int DisplayWidth, int DisplayHeight, Vector3 CameraPosition, bool CameraCut, float EffectTimeSeconds);

internal readonly record struct NativeRigidDraw(ulong MeshToken, RigidInstanceDraw Draw, RenderAnchor? Anchor = null);

internal sealed unsafe class NativeFramePacketWriter
{
    private const int BlockCount = 2;
    private static readonly int BlockTableBytes = BlockCount * sizeof(khaoz_render_packet_block);
    private static readonly int ViewOffset = sizeof(khaoz_render_packet_header) + BlockTableBytes;
    private static readonly int RigidOffset = ViewOffset + sizeof(khaoz_render_frame_view);

    // The packet ABI requires an eight-byte-aligned base even when the caller sends an empty rigid stream.
    private ulong[] _arena = [];

    private readonly List<NativeRigidDraw> _rigid = new();

    internal ReadOnlySpan<byte> Write(in FrameView view, in NativeFrameViewInputs inputs,
        IReadOnlyList<SceneInstances.Instance> instances, MeshSlotMap meshes, out ulong digest)
    {
        _rigid.Clear();
        for (int i = 0; i < instances.Count; i++)
        {
            var instance = instances[i];
            MeshHandle mesh = instance.Mesh;
            if (!meshes.IsValid(mesh.Index, mesh.Generation)) continue;

            var draw = new RigidInstanceDraw(mesh, instance.Anchored?.Local ?? instance.World)
            {
                Tint = instance.Tint,
                Material = instance.Material,
                Dissolve = instance.DissolveThreshold,
                DissolveEdgeWidth = instance.DissolveEdgeWidth,
                DissolveEdgeColor = (Color)instance.DissolveEdge,
                DissolveComplement = instance.DissolveComplement,
                CastsShadows = instance.CastsShadows,
                InvertShadowDissolve = instance.InvertShadowDissolve,
                ShadowOnly = instance.ShadowOnly,
                ShadowMobility = instance.ShadowMobility,
                Motion = instance.Motion,
                CutInsideInteriors = instance.InteriorCutRequested,
            };
            // Before native mesh registration the packet identifies the live scene slot and its generation.
            ulong meshToken = ((ulong)(uint)mesh.Generation << 32) | (uint)mesh.Index;
            _rigid.Add(new(meshToken, draw, instance.Anchored?.Anchor));
        }

        return Write(in view, in inputs, CollectionsMarshal.AsSpan(_rigid), out digest);
    }

    /// <summary>Writes one frame into pinned storage borrowed until the next write.</summary>
    internal ReadOnlySpan<byte> Write(in FrameView view, in NativeFrameViewInputs inputs,
        ReadOnlySpan<NativeRigidDraw> draws, out ulong digest)
    {
        int rigidBytes = checked(draws.Length * sizeof(khaoz_render_rigid_instance));
        int packetBytes = checked(RigidOffset + rigidBytes);
        int words = packetBytes / sizeof(ulong);
        if (words > _arena.Length)
        {
            int capacity = Math.Max(words, Math.Min(int.MaxValue / sizeof(ulong), _arena.Length * 2));
            _arena = GC.AllocateUninitializedArray<ulong>(capacity, pinned: true);
        }

        Span<byte> packet = MemoryMarshal.AsBytes(_arena.AsSpan(0, words));
        MemoryMarshal.Write(packet, new khaoz_render_packet_header
        {
            version = KhaozNative.KHAOZ_RENDER_PACKET_VERSION,
            header_size = (uint)sizeof(khaoz_render_packet_header),
            total_size = (uint)packetBytes,
            block_count = BlockCount,
        });

        var blocks = MemoryMarshal.Cast<byte, khaoz_render_packet_block>(
            packet.Slice(sizeof(khaoz_render_packet_header), BlockTableBytes));
        blocks[0] = new khaoz_render_packet_block
        {
            kind = (uint)KHAOZ_RENDER_BLOCK_FRAME_VIEW,
            offset = (uint)ViewOffset,
            size = (uint)sizeof(khaoz_render_frame_view),
            count = 1,
            stride = (uint)sizeof(khaoz_render_frame_view),
        };
        blocks[1] = new khaoz_render_packet_block
        {
            kind = (uint)KHAOZ_RENDER_BLOCK_RIGID_INSTANCES,
            offset = (uint)RigidOffset,
            size = (uint)rigidBytes,
            count = (uint)draws.Length,
            stride = (uint)sizeof(khaoz_render_rigid_instance),
        };

        MemoryMarshal.Write(packet[ViewOffset..], PackView(in view, in inputs));
        var instances = MemoryMarshal.Cast<byte, khaoz_render_rigid_instance>(packet[RigidOffset..]);
        for (int i = 0; i < draws.Length; i++)
            instances[i] = PackRigid(in draws[i]);

        digest = DigestPayloads(packet[ViewOffset..]);
        return packet;
    }

    private static khaoz_render_frame_view PackView(in FrameView view, in NativeFrameViewInputs inputs)
    {
        var packed = new khaoz_render_frame_view
        {
            frame_index = view.FrameIndex,
            viewport_x = inputs.ViewportX,
            viewport_y = inputs.ViewportY,
            viewport_width = inputs.ViewportWidth,
            viewport_height = inputs.ViewportHeight,
            internal_width = view.Width,
            internal_height = view.Height,
            display_width = inputs.DisplayWidth,
            display_height = inputs.DisplayHeight,
            camera_cut = inputs.CameraCut ? 1u : 0u,
            effect_time_seconds = inputs.EffectTimeSeconds,
        };
        WriteFloats(packed.absolute_view_projection, view.AbsoluteViewProjection);
        WriteFloats(packed.view, view.View);
        WriteFloats(packed.projection, view.Projection);
        WriteFloats(packed.view_projection, view.ViewProjection);
        WriteFloats(packed.render_origin, view.RenderOrigin);
        WriteFloats(packed.jitter_pixels, view.JitterPixels);
        WriteFloats(packed.jitter_clip, view.JitterClip);
        WriteFloats(packed.camera_position, inputs.CameraPosition);
        return packed;
    }

    private static khaoz_render_rigid_instance PackRigid(in NativeRigidDraw input)
    {
        var draw = input.Draw;
        RenderAnchor anchor = input.Anchor.GetValueOrDefault();
        khaoz_render_rigid_flags flags = input.Anchor.HasValue ? KHAOZ_RENDER_RIGID_ANCHORED : 0;
        if (draw.CastsShadows) flags |= KHAOZ_RENDER_RIGID_CASTS_SHADOWS;
        if (draw.ShadowOnly) flags |= KHAOZ_RENDER_RIGID_SHADOW_ONLY;
        if (draw.InvertShadowDissolve) flags |= KHAOZ_RENDER_RIGID_INVERT_SHADOW_DISSOLVE;
        if (draw.ShadowMobility == ShadowCasterMobility.Dynamic) flags |= KHAOZ_RENDER_RIGID_DYNAMIC_SHADOW;
        if (draw.CutInsideInteriors) flags |= KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS;

        var packed = new khaoz_render_rigid_instance
        {
            mesh_token = input.MeshToken,
            motion_key = draw.Motion.Value,
            anchor_x = anchor.X,
            anchor_y = anchor.Y,
            anchor_z = anchor.Z,
            specular = draw.Material.Specular,
            shininess = draw.Material.Shininess,
            dissolve = draw.Dissolve,
            dissolve_edge_width = draw.DissolveEdgeWidth,
            dissolve_complement = draw.DissolveComplement,
            flags = (uint)flags,
        };
        WriteFloats(packed.transform, draw.World);
        WriteFloats(packed.tint, draw.Tint.ToVector4());
        WriteFloats(packed.emissive, draw.Material.Emissive.ToVector4());
        WriteFloats(packed.dissolve_edge_color, draw.DissolveEdgeColor.ToVector4());
        return packed;
    }

    private static void WriteFloats<T>(Span<float> target, in T value) where T : unmanaged
        => MemoryMarshal.Write(MemoryMarshal.AsBytes(target), in value);

    private static ulong DigestPayloads(ReadOnlySpan<byte> payloads)
    {
        ulong digest = 14695981039346656037UL;
        foreach (byte value in payloads)
            digest = unchecked((digest ^ value) * 1099511628211UL);
        return digest;
    }
}
