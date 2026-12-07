using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Rendering;
using static KhaozEngine.Native.Interop.khaoz_render_block_kind;
using static KhaozEngine.Native.Interop.khaoz_render_rigid_flags;

namespace KhaozEngine.Render3D.Internal;

internal readonly record struct NativeFrameViewInputs(int ViewportX, int ViewportY, int ViewportWidth, int ViewportHeight,
    int DisplayWidth, int DisplayHeight, Vector3 CameraPosition, bool CameraCut, float EffectTimeSeconds);

internal readonly ref struct NativeRigidVisibility(ReadOnlySpan<bool> retained, ReadOnlySpan<bool> mainPass)
{
    internal ReadOnlySpan<bool> Retained { get; } = retained;
    internal ReadOnlySpan<bool> MainPass { get; } = mainPass;
}

internal readonly record struct NativeRigidDraw(ulong MeshKey, RigidInstanceDraw Draw, RenderAnchor? Anchor = null,
    bool EarlyCulled = false, bool MainPassCulled = false);

internal sealed unsafe class NativeFramePacketWriter
{
    private const int BlockCount = 6;
    private static readonly int BlockTableBytes = BlockCount * sizeof(khaoz_render_packet_block);
    private static readonly int ViewOffset = sizeof(khaoz_render_packet_header) + BlockTableBytes;
    private static readonly int PostOffset = ViewOffset + sizeof(khaoz_render_frame_view);
    private static readonly int QualityOffset = PostOffset + sizeof(khaoz_render_post_settings);
    private static readonly int FeaturesOffset = QualityOffset + sizeof(khaoz_render_quality_settings);
    private static readonly int RigidOffset = FeaturesOffset + sizeof(khaoz_render_required_features);

    private BlockRevision<khaoz_render_post_settings> _postRevision;
    private BlockRevision<khaoz_render_quality_settings> _qualityRevision;
    private int _packetBytes;

    // The packet ABI requires an eight-byte-aligned base even when the caller sends an empty rigid stream.
    private ulong[] _arena = [];

    private readonly List<NativeRigidDraw> _rigid = new();

    internal ReadOnlySpan<byte> Packet => MemoryMarshal.AsBytes(_arena.AsSpan())[.._packetBytes];

    internal ReadOnlySpan<byte> Write(in FrameView view, in NativeFrameViewInputs inputs,
        IReadOnlyList<SceneInstances.Instance> instances, NativeRigidVisibility visibility,
        in NativeFrameSettings settings, NativeFrameFeatures features, ReadOnlySpan<LineRenderer.LineVertex> lines,
        out ulong digest)
    {
        _rigid.Clear();
        for (int i = 0; i < instances.Count; i++)
        {
            var instance = instances[i];
            MeshHandle mesh = instance.Mesh;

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
                CutInsideInteriors = instance.CutInsideInteriors,
            };
            ulong meshKey = ((ulong)(uint)mesh.Generation << 32) | (uint)mesh.Index;
            bool earlyCulled = !visibility.Retained.IsEmpty && !visibility.Retained[i];
            bool mainPassCulled = !earlyCulled && !draw.ShadowOnly
                && !visibility.MainPass.IsEmpty && !visibility.MainPass[i];
            _rigid.Add(new(meshKey, draw, instance.Anchored?.Anchor, earlyCulled, mainPassCulled));
        }

        return Write(in view, in inputs, CollectionsMarshal.AsSpan(_rigid), out digest, settings, features, lines);
    }

    /// <summary>Writes one frame into pinned storage borrowed until the next write.</summary>
    internal ReadOnlySpan<byte> Write(in FrameView view, in NativeFrameViewInputs inputs,
        ReadOnlySpan<NativeRigidDraw> draws, out ulong digest, in NativeFrameSettings settings = default,
        NativeFrameFeatures features = default, ReadOnlySpan<LineRenderer.LineVertex> lines = default)
    {
        int rigidBytes = checked(draws.Length * sizeof(khaoz_render_rigid_instance));
        int lineOffset = checked(RigidOffset + rigidBytes);
        int packetBytes = checked(lineOffset + lines.Length * sizeof(khaoz_render_line_vertex));
        int words = (int)((packetBytes + (long)sizeof(ulong) - 1) / sizeof(ulong));
        if (words > _arena.Length)
        {
            int capacity = Math.Max(words, (int)Math.Min(int.MaxValue / sizeof(ulong), (long)_arena.Length * 2));
            _arena = GC.AllocateUninitializedArray<ulong>(capacity, pinned: true);
        }

        _packetBytes = packetBytes;
        Span<byte> packet = MemoryMarshal.AsBytes(_arena.AsSpan(0, words))[..packetBytes];
        MemoryMarshal.Write(packet, new khaoz_render_packet_header
        {
            version = KhaozNative.KHAOZ_RENDER_PACKET_VERSION,
            header_size = (uint)sizeof(khaoz_render_packet_header),
            total_size = (uint)packetBytes,
            block_count = BlockCount,
        });

        var blocks = MemoryMarshal.Cast<byte, khaoz_render_packet_block>(
            packet.Slice(sizeof(khaoz_render_packet_header), BlockTableBytes));
        blocks[0] = Block<khaoz_render_frame_view>(KHAOZ_RENDER_BLOCK_FRAME_VIEW, ViewOffset);
        blocks[1] = Block<khaoz_render_post_settings>(KHAOZ_RENDER_BLOCK_POST_SETTINGS, PostOffset,
            revision: _postRevision.For(in settings.Post));
        blocks[2] = Block<khaoz_render_quality_settings>(KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS, QualityOffset,
            revision: _qualityRevision.For(in settings.Quality));
        blocks[3] = Block<khaoz_render_required_features>(KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES, FeaturesOffset);
        blocks[4] = Block<khaoz_render_rigid_instance>(KHAOZ_RENDER_BLOCK_RIGID_INSTANCES, RigidOffset, draws.Length);
        blocks[5] = Block<khaoz_render_line_vertex>(KHAOZ_RENDER_BLOCK_DISPLAY_LINES, lineOffset, lines.Length);

        MemoryMarshal.Write(packet[ViewOffset..], PackView(in view, in inputs));
        MemoryMarshal.Write(packet[PostOffset..], in settings.Post);
        MemoryMarshal.Write(packet[QualityOffset..], in settings.Quality);
        MemoryMarshal.Write(packet[FeaturesOffset..], new khaoz_render_required_features { bits = features.Bits });
        var instances = MemoryMarshal.Cast<byte, khaoz_render_rigid_instance>(packet[RigidOffset..lineOffset]);
        for (int i = 0; i < draws.Length; i++)
            instances[i] = PackRigid(in draws[i]);
        MemoryMarshal.AsBytes(lines).CopyTo(packet[lineOffset..]);

        digest = DigestBlocks(packet, blocks);
        return packet;
    }

    private static khaoz_render_packet_block Block<T>(khaoz_render_block_kind kind, int offset, int count = 1,
        uint revision = 0) where T : unmanaged => new()
    {
        kind = (uint)kind,
        offset = (uint)offset,
        size = (uint)(count * sizeof(T)),
        count = (uint)count,
        stride = (uint)sizeof(T),
        revision = revision,
    };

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
        if (input.EarlyCulled) flags |= KHAOZ_RENDER_RIGID_EARLY_CULLED;
        if (input.MainPassCulled) flags |= KHAOZ_RENDER_RIGID_MAIN_PASS_CULLED;

        var packed = new khaoz_render_rigid_instance
        {
            mesh_key = input.MeshKey,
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

    private static ulong DigestBlocks(ReadOnlySpan<byte> packet, ReadOnlySpan<khaoz_render_packet_block> blocks)
    {
        ulong digest = 14695981039346656037UL;
        Span<byte> prefix = stackalloc byte[8];
        foreach (ref readonly var block in blocks)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(prefix, block.kind);
            BinaryPrimitives.WriteUInt32LittleEndian(prefix[4..], block.size);
            digest = HashBytes(digest, prefix);
            digest = HashBytes(digest, packet.Slice((int)block.offset, (int)block.size));
        }
        return digest;
    }

    private static ulong HashBytes(ulong digest, ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
            digest = unchecked((digest ^ value) * 1099511628211UL);
        return digest;
    }

    private struct BlockRevision<T> where T : unmanaged
    {
        private T _previous;
        private uint _revision;
        private bool _written;

        internal uint For(in T current)
        {
            if (!_written || !Bytes(in _previous).SequenceEqual(Bytes(in current)))
            {
                _written = true;
                _previous = current;
                _revision = unchecked(_revision + 1);
            }
            return _revision;
        }

        private static ReadOnlySpan<byte> Bytes(in T value) =>
            MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in value, 1));
    }

}
