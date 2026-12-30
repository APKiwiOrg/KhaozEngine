using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D.Internal;

internal readonly record struct NativeFrameViewInputs(int ViewportX, int ViewportY, int ViewportWidth, int ViewportHeight,
    int DisplayWidth, int DisplayHeight, Vector3 CameraPosition, bool CameraCut, float EffectTimeSeconds)
{
    internal khaoz_render_temporal_settings? Temporal { get; init; }
    internal khaoz_render_temporal_resolve_settings? TemporalResolve { get; init; }
    internal SceneDebugView DebugView { get; init; }
    internal NativeInactiveMotionRows InactiveMotion { get; init; }
    internal List<NativeRigidDraw>? PreviousRigid { get; init; }
    internal NativeSkinStream? Skins { get; init; }
    internal NativeSkinStream? MissedSkins { get; init; }
    internal NativeHighlights? Highlights { get; init; }
    internal NativeFoliage? Foliage { get; init; }
    internal bool CpuSkinning { get; init; }
    internal bool HasSkins => Skins is not null || Highlights is { HasSkinnedPart: true };
}

/// <summary>The keyed rows submitted while motion was off: every row before the first active one, then the listed late rows.</summary>
internal readonly record struct NativeInactiveMotionRows(int LeadingEnd, HashSet<int>? Late)
{
    internal bool Contains(int row) => row < LeadingEnd || Late?.Contains(row) == true;
}

internal readonly ref struct NativeRigidVisibility(ReadOnlySpan<bool> retained, ReadOnlySpan<bool> mainPass)
{
    internal ReadOnlySpan<bool> Retained { get; } = retained;
    internal ReadOnlySpan<bool> MainPass { get; } = mainPass;
}

internal readonly record struct NativeRigidDraw(ulong MeshKey, RigidInstanceDraw Draw, RenderAnchor? Anchor = null,
    bool EarlyCulled = false, bool MainPassCulled = false, bool SkipMotionWrite = false);

internal sealed unsafe class NativeFramePacketWriter
{
    private readonly NativeFramePacketBlocks _blocks = new();
    private int _packetBytes;

    // The packet ABI requires an eight-byte-aligned base even when the caller sends an empty rigid stream.
    private ulong[] _arena = [];

    private readonly List<NativeRigidDraw> _rigid = new();

    internal ReadOnlySpan<byte> Packet => MemoryMarshal.AsBytes(_arena.AsSpan())[.._packetBytes];

    /// <summary>Computes the managed reference digest for the last written packet.</summary>
    internal ulong ComputeDigest()
    {
        var packet = Packet;
        var header = MemoryMarshal.Read<khaoz_render_packet_header>(packet);
        int tableBytes = (int)header.block_count * sizeof(khaoz_render_packet_block);
        var blocks = MemoryMarshal.Cast<byte, khaoz_render_packet_block>(packet.Slice((int)header.header_size, tableBytes));
        return DigestBlocks(packet, blocks);
    }

    internal ReadOnlySpan<byte> Write(in FrameView view, in NativeFrameViewInputs inputs,
        ReadOnlySpan<SceneInstances.Instance> instances, NativeRigidVisibility visibility,
        in NativeFrameSettings settings, NativeFrameFeatures features, ReadOnlySpan<LineRenderer.LineVertex> lines,
        ReadOnlySpan<ModelRenderer.PointLightData> lights = default,
        in khaoz_render_point_cluster_view pointClusterView = default, NativeScreenEffects effects = default,
        NativeGroundDecals decals = default, NativeWater water = default, NativeDebugEffects debugEffects = default)
    {
        _rigid.Clear();
        for (int i = 0; i < instances.Length; i++)
        {
            ref readonly var instance = ref instances[i];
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
            ulong meshKey = NativeSceneAssets.MeshKey(mesh);
            bool earlyCulled = !visibility.Retained.IsEmpty && !visibility.Retained[i];
            bool mainPassCulled = !earlyCulled && !draw.ShadowOnly
                && !visibility.MainPass.IsEmpty && !visibility.MainPass[i];
            bool skipMotionWrite = !draw.Motion.IsNone && !draw.ShadowOnly && inputs.InactiveMotion.Contains(i);
            _rigid.Add(new(meshKey, draw, instance.Anchored?.Anchor, earlyCulled, mainPassCulled, skipMotionWrite));
        }

        return Write(in view, in inputs, CollectionsMarshal.AsSpan(_rigid), settings, features, lines,
            lights, in pointClusterView, effects, decals, water, debugEffects);
    }

    /// <summary>Writes one frame into pinned storage borrowed until the next write.</summary>
    internal ReadOnlySpan<byte> Write(in FrameView view, in NativeFrameViewInputs inputs,
        ReadOnlySpan<NativeRigidDraw> draws, in NativeFrameSettings settings = default,
        NativeFrameFeatures features = default, ReadOnlySpan<LineRenderer.LineVertex> lines = default,
        ReadOnlySpan<ModelRenderer.PointLightData> lights = default,
        in khaoz_render_point_cluster_view pointClusterView = default, NativeScreenEffects effects = default,
        NativeGroundDecals decals = default, NativeWater water = default, NativeDebugEffects debugEffects = default)
    {
        var input = new NativeFramePacketBlocks.Inputs(in view, in inputs, draws, in settings, features, lines,
            lights, in pointClusterView, effects, decals, water, debugEffects);
        int headerBytes = sizeof(khaoz_render_packet_header);
        Span<int> rows = stackalloc int[NativeFramePacketBlocks.RegistryCount];
        int blockCount = NativeFramePacketBlocks.Select(rows, in input);
        ReadOnlySpan<int> selected = rows[..blockCount];
        Span<khaoz_render_packet_block> blocks = stackalloc khaoz_render_packet_block[blockCount];
        int tableBytes = blocks.Length * sizeof(khaoz_render_packet_block);
        int packetBytes = NativeFramePacketBlocks.Layout(blocks, selected, headerBytes + tableBytes, in input);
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
            header_size = (uint)headerBytes,
            total_size = (uint)packetBytes,
            block_count = (uint)blockCount,
        });

        _blocks.Write(packet, blocks, selected, in input);
        MemoryMarshal.AsBytes(blocks).CopyTo(packet.Slice(headerBytes, tableBytes));
        return packet;
    }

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
}
