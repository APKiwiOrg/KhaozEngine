using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Rendering;
using static KhaozEngine.Native.Interop.khaoz_render_block_kind;
using static KhaozEngine.Native.Interop.khaoz_render_rigid_flags;

namespace KhaozEngine.Render3D.Internal;

internal sealed unsafe class NativeFramePacketBlocks
{
    internal readonly ref struct Inputs(in FrameView view, in NativeFrameViewInputs viewport,
        ReadOnlySpan<NativeRigidDraw> draws, in NativeFrameSettings settings, NativeFrameFeatures features,
        ReadOnlySpan<LineRenderer.LineVertex> lines, ReadOnlySpan<ModelRenderer.PointLightData> lights,
        in khaoz_render_point_cluster_view pointClusterView, NativeScreenEffects effects, NativeGroundDecals decals,
        NativeWater water, NativeDebugEffects debugEffects)
    {
        internal readonly ref readonly FrameView View = ref view;
        internal readonly ref readonly NativeFrameViewInputs Viewport = ref viewport;
        internal readonly ref readonly NativeFrameSettings Settings = ref settings;
        internal readonly ReadOnlySpan<NativeRigidDraw> Draws = draws;
        internal readonly ReadOnlySpan<LineRenderer.LineVertex> Lines = lines;
        internal readonly ReadOnlySpan<ModelRenderer.PointLightData> Lights = lights;
        internal readonly ref readonly khaoz_render_point_cluster_view PointClusterView = ref pointClusterView;
        internal readonly NativeScreenEffects Effects = effects;
        internal readonly NativeGroundDecals Decals = decals;
        internal readonly NativeWater Water = water;
        internal readonly NativeDebugEffects DebugEffects = debugEffects;
        internal readonly NativeFrameFeatures Features = features;
    }

    private delegate int RowCount(in Inputs inputs);
    private delegate bool BlockPresence(in Inputs inputs);
    private delegate void BlockWrite(Span<byte> payload, in Inputs inputs);
    private delegate uint BlockRevisionRead(NativeFramePacketBlocks state, in Inputs inputs);

    private readonly record struct Block(khaoz_render_block_kind Kind, int Stride, int Alignment,
        BlockWrite Write, RowCount? Count, BlockRevisionRead? Revision, BlockPresence? Present)
    {
        internal static Block Of<T>(khaoz_render_block_kind kind, BlockWrite write, RowCount? count = null,
            BlockRevisionRead? revision = null, BlockPresence? present = null) where T : unmanaged =>
            new(kind, sizeof(T), (int)KhaozNative.KHAOZ_RENDER_PACKET_ALIGNMENT, write, count, revision, present);
    }

    private static readonly Block[] Registry =
    [
        Block.Of<khaoz_render_frame_view>(KHAOZ_RENDER_BLOCK_FRAME_VIEW,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, PackView(in input.View, in input.Viewport))),
        Block.Of<khaoz_render_post_settings>(KHAOZ_RENDER_BLOCK_POST_SETTINGS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, in input.Settings.Post),
            revision: static (NativeFramePacketBlocks state, in Inputs input) => state._postRevision.For(in input.Settings.Post)),
        Block.Of<khaoz_render_quality_settings>(KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, in input.Settings.Quality),
            revision: static (NativeFramePacketBlocks state, in Inputs input) => state._qualityRevision.For(in input.Settings.Quality)),
        Block.Of<khaoz_render_required_features>(KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES,
            static (Span<byte> bytes, in Inputs input) =>
                MemoryMarshal.Write(bytes, new khaoz_render_required_features { bits = input.Features.Bits })),
        Block.Of<khaoz_render_rigid_instance>(KHAOZ_RENDER_BLOCK_RIGID_INSTANCES, WriteRigid,
            count: static (in Inputs input) => input.Draws.Length),
        Block.Of<khaoz_render_shadow_settings>(KHAOZ_RENDER_BLOCK_SHADOW_SETTINGS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, in input.Settings.Shadow),
            revision: static (NativeFramePacketBlocks state, in Inputs input) => state._shadowRevision.For(in input.Settings.Shadow),
            // Without a key shadow the lamps still ask it whether terrain casts.
            present: static (in Inputs input) =>
                input.Settings.Shadow.requested_mode != (uint)ShadowMode.Off || input.Settings.Shadow.terrain_casts_shadows != 0),
        Block.Of<khaoz_render_line_vertex>(KHAOZ_RENDER_BLOCK_DISPLAY_LINES,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.AsBytes(input.Lines).CopyTo(bytes),
            count: static (in Inputs input) => input.Lines.Length),
        Block.Of<khaoz_render_shadow_capture>(KHAOZ_RENDER_BLOCK_SHADOW_CAPTURE,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, in input.Settings.ShadowCapture),
            present: static (in Inputs input) => input.Settings.ShadowCapture.count != 0),
        Block.Of<khaoz_render_palette_entry>(KHAOZ_RENDER_BLOCK_PALETTE,
            static (Span<byte> bytes, in Inputs input) => WritePalette(bytes, input.Settings.Palette),
            count: static (in Inputs input) => input.Settings.Palette.Length,
            present: static (in Inputs input) => !input.Settings.Palette.IsEmpty),
        Block.Of<khaoz_render_point_light>(KHAOZ_RENDER_BLOCK_POINT_LIGHTS,
            static (Span<byte> bytes, in Inputs input) => NativePointLightPacket.Write(bytes, input.Lights),
            count: static (in Inputs input) => input.Lights.Length,
            present: static (in Inputs input) => !input.Lights.IsEmpty),
        Block.Of<khaoz_render_point_cluster_view>(KHAOZ_RENDER_BLOCK_POINT_CLUSTER_VIEW,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, in input.PointClusterView),
            present: static (in Inputs input) => !input.Lights.IsEmpty || input.Water.DimsReceivers),
        Block.Of<khaoz_render_point_shadow_settings>(KHAOZ_RENDER_BLOCK_POINT_SHADOW_SETTINGS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, in input.Settings.PointShadow),
            revision: static (NativeFramePacketBlocks state, in Inputs input) => state._pointShadowRevision.For(in input.Settings.PointShadow),
            present: static (in Inputs input) => input.Settings.PointShadow.enabled != 0),
        Block.Of<khaoz_render_environment_settings>(KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, in input.Settings.Environment),
            revision: static (NativeFramePacketBlocks state, in Inputs input) => state._environmentRevision.For(in input.Settings.Environment),
            present: static (in Inputs input) => input.Settings.Environment.flags != 0 ||
                input.Settings.Post.indirect_mode == (uint)IndirectDiffuseMode.Directional),
        Block.Of<khaoz_render_distortion_sprite>(KHAOZ_RENDER_BLOCK_DISTORTION_SPRITES,
            static (Span<byte> bytes, in Inputs input) => input.Effects.WriteSprites(bytes),
            count: static (in Inputs input) => input.Effects.Sprites.Length,
            present: static (in Inputs input) => !input.Effects.Sprites.IsEmpty),
        Block.Of<khaoz_render_distortion_settings>(KHAOZ_RENDER_BLOCK_DISTORTION_SETTINGS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, in input.Effects.Distortion),
            present: static (in Inputs input) => !input.Effects.Sprites.IsEmpty),
        Block.Of<khaoz_render_temporal_settings>(KHAOZ_RENDER_BLOCK_TEMPORAL_SETTINGS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, input.Viewport.Temporal.GetValueOrDefault()),
            present: static (in Inputs input) => input.Viewport.Temporal.HasValue),
        Block.Of<khaoz_render_temporal_resolve_settings>(KHAOZ_RENDER_BLOCK_TEMPORAL_RESOLVE_SETTINGS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, input.Viewport.TemporalResolve.GetValueOrDefault()),
            present: static (in Inputs input) => input.Viewport.TemporalResolve.HasValue),
        Block.Of<khaoz_render_debug_settings>(KHAOZ_RENDER_BLOCK_DEBUG_SETTINGS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes,
                new khaoz_render_debug_settings { mode = (uint)input.Viewport.DebugView }),
            present: static (in Inputs input) => input.Viewport.DebugView != SceneDebugView.None),
        Block.Of<khaoz_render_rigid_instance>(KHAOZ_RENDER_BLOCK_PREVIOUS_RIGID,
            static (Span<byte> bytes, in Inputs input) => WriteRows(bytes, CollectionsMarshal.AsSpan(input.Viewport.PreviousRigid)),
            count: static (in Inputs input) => input.Viewport.PreviousRigid!.Count,
            present: static (in Inputs input) => input.Viewport.PreviousRigid is { Count: > 0 }),
        Block.Of<khaoz_render_transition_settings>(KHAOZ_RENDER_BLOCK_TRANSITION_SETTINGS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, in input.Effects.Transition),
            present: static (in Inputs input) => input.Effects.HasTransition),
        Block.Of<khaoz_render_shadow_blob>(KHAOZ_RENDER_BLOCK_SHADOW_BLOBS,
            static (Span<byte> bytes, in Inputs input) => input.Decals.WriteBlobs(bytes),
            count: static (in Inputs input) => input.Decals.Blobs.Length,
            present: static (in Inputs input) => !input.Decals.Blobs.IsEmpty),
        Block.Of<khaoz_render_ground_decal>(KHAOZ_RENDER_BLOCK_GROUND_DECALS,
            static (Span<byte> bytes, in Inputs input) => input.Decals.WriteDecals(bytes),
            count: static (in Inputs input) => input.Decals.Decals.Length,
            present: static (in Inputs input) => !input.Decals.Decals.IsEmpty),
        Block.Of<khaoz_render_decal_settings>(KHAOZ_RENDER_BLOCK_DECAL_SETTINGS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, in input.Decals.Settings),
            present: static (in Inputs input) => !input.Decals.IsEmpty),
        Block.Of<khaoz_render_ambient_occlusion>(KHAOZ_RENDER_BLOCK_AMBIENT_OCCLUSION,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, in input.Settings.AmbientOcclusion),
            present: static (in Inputs input) => input.Settings.AmbientOcclusion.strength != 0),
        Block.Of<khaoz_render_skinned_instance>(KHAOZ_RENDER_BLOCK_SKINNED_INSTANCES,
            static (Span<byte> bytes, in Inputs input) => input.Viewport.Skins!.WriteRows(bytes),
            count: static (in Inputs input) => input.Viewport.Skins!.RowCount,
            present: static (in Inputs input) => input.Viewport.Skins is not null),
        Block.Of<khaoz_render_bone_matrix>(KHAOZ_RENDER_BLOCK_BONE_PALETTE,
            static (Span<byte> bytes, in Inputs input) => input.Viewport.Skins!.WriteBones(bytes),
            count: static (in Inputs input) => input.Viewport.Skins!.BoneCount,
            present: static (in Inputs input) => input.Viewport.Skins is { BoneCount: > 0 }),
        Block.Of<khaoz_render_skinning_settings>(KHAOZ_RENDER_BLOCK_SKINNING_SETTINGS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, new khaoz_render_skinning_settings
            {
                cpu_skinning = input.Viewport.CpuSkinning ? 1u : 0u, fused_transforms = NativeFrameMath.FusedTransforms,
            }),
            present: static (in Inputs input) => input.Viewport.HasSkins),
        Block.Of<khaoz_render_water_settings>(KHAOZ_RENDER_BLOCK_WATER_SETTINGS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, in input.Water.Settings),
            present: static (in Inputs input) => !input.Water.IsEmpty),
        Block.Of<khaoz_render_water_look>(KHAOZ_RENDER_BLOCK_WATER_LOOKS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.AsBytes(input.Water.Looks).CopyTo(bytes),
            count: static (in Inputs input) => input.Water.Looks.Length,
            present: static (in Inputs input) => !input.Water.Looks.IsEmpty),
        Block.Of<khaoz_render_water_plane>(KHAOZ_RENDER_BLOCK_WATER_PLANES,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.AsBytes(input.Water.Planes).CopyTo(bytes),
            count: static (in Inputs input) => input.Water.Planes.Length,
            present: static (in Inputs input) => !input.Water.Planes.IsEmpty),
        Block.Of<khaoz_render_water_focus_axes>(KHAOZ_RENDER_BLOCK_WATER_FOCUS_AXES,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.AsBytes(input.Water.FocusAxes).CopyTo(bytes),
            count: static (in Inputs input) => input.Water.FocusAxes.Length,
            present: static (in Inputs input) => !input.Water.FocusAxes.IsEmpty),
        Block.Of<khaoz_render_skinned_instance>(KHAOZ_RENDER_BLOCK_PREVIOUS_SKINS,
            static (Span<byte> bytes, in Inputs input) => input.Viewport.MissedSkins!.WriteRows(bytes),
            count: static (in Inputs input) => input.Viewport.MissedSkins!.RowCount,
            present: static (in Inputs input) => input.Viewport.MissedSkins is { RowCount: > 0 }),
        Block.Of<khaoz_render_bone_matrix>(KHAOZ_RENDER_BLOCK_PREVIOUS_BONES,
            static (Span<byte> bytes, in Inputs input) => input.Viewport.MissedSkins!.WriteBones(bytes),
            count: static (in Inputs input) => input.Viewport.MissedSkins!.BoneCount,
            present: static (in Inputs input) => input.Viewport.MissedSkins is { BoneCount: > 0 }),
        Block.Of<khaoz_render_water_bathymetry>(KHAOZ_RENDER_BLOCK_WATER_BATHYMETRY,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, in input.Water.Bathymetry),
            present: static (in Inputs input) => input.Water.HasBathymetry),
        Block.Of<khaoz_render_water_optics>(KHAOZ_RENDER_BLOCK_WATER_OPTICS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.AsBytes(input.Water.Optics).CopyTo(bytes),
            count: static (in Inputs input) => input.Water.Optics.Length,
            present: static (in Inputs input) => !input.Water.Optics.IsEmpty),
        Block.Of<khaoz_render_water_caustic_view>(KHAOZ_RENDER_BLOCK_WATER_CAUSTIC_VIEW,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, in input.Water.Caustics),
            present: static (in Inputs input) => input.Water.ThrowsCaustics),
        Block.Of<khaoz_render_silhouette>(KHAOZ_RENDER_BLOCK_SILHOUETTES,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.AsBytes(input.Viewport.Highlights!.Silhouettes).CopyTo(bytes),
            count: static (in Inputs input) => input.Viewport.Highlights!.Silhouettes.Length,
            present: static (in Inputs input) => input.Viewport.Highlights is { Silhouettes.IsEmpty: false }),
        Block.Of<khaoz_render_outline_group>(KHAOZ_RENDER_BLOCK_OUTLINE_GROUPS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.AsBytes(input.Viewport.Highlights!.Groups).CopyTo(bytes),
            count: static (in Inputs input) => input.Viewport.Highlights!.Groups.Length,
            present: static (in Inputs input) => input.Viewport.Highlights is { Groups.IsEmpty: false }),
        Block.Of<khaoz_render_outline_part>(KHAOZ_RENDER_BLOCK_OUTLINE_PARTS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.AsBytes(input.Viewport.Highlights!.Parts).CopyTo(bytes),
            count: static (in Inputs input) => input.Viewport.Highlights!.Parts.Length,
            present: static (in Inputs input) => input.Viewport.Highlights is { Parts.IsEmpty: false }),
        Block.Of<khaoz_render_line_vertex>(KHAOZ_RENDER_BLOCK_DISPLAY_FILLS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.AsBytes(input.DebugEffects.Fills).CopyTo(bytes),
            count: static (in Inputs input) => input.DebugEffects.Fills.Length,
            present: static (in Inputs input) => !input.DebugEffects.Fills.IsEmpty),
        Block.Of<khaoz_render_line_vertex>(KHAOZ_RENDER_BLOCK_DEPTH_LINES,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.AsBytes(input.DebugEffects.DepthLines).CopyTo(bytes),
            count: static (in Inputs input) => input.DebugEffects.DepthLines.Length,
            present: static (in Inputs input) => !input.DebugEffects.DepthLines.IsEmpty),
        Block.Of<khaoz_render_effect_settings>(KHAOZ_RENDER_BLOCK_EFFECT_SETTINGS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, input.DebugEffects.Settings),
            present: static (in Inputs input) => input.DebugEffects.HasRows),
        Block.Of<khaoz_render_display_billboard>(KHAOZ_RENDER_BLOCK_DISPLAY_BILLBOARDS,
            static (Span<byte> bytes, in Inputs input) => input.DebugEffects.Billboards.WriteRows(bytes),
            count: static (in Inputs input) => input.DebugEffects.Billboards.Count,
            present: static (in Inputs input) => input.DebugEffects.Billboards.Count > 0),
        Block.Of<khaoz_render_beam>(KHAOZ_RENDER_BLOCK_BEAMS,
            static (Span<byte> bytes, in Inputs input) => NativeEffectRows.WriteBeams(bytes, input.DebugEffects.Beams),
            count: static (in Inputs input) => input.DebugEffects.Beams.Length,
            present: static (in Inputs input) => !input.DebugEffects.Beams.IsEmpty),
        Block.Of<khaoz_render_trail_style>(KHAOZ_RENDER_BLOCK_TRAIL_STYLES,
            static (Span<byte> bytes, in Inputs input) => NativeEffectRows.WriteTrails(bytes, input.DebugEffects.Trails),
            count: static (in Inputs input) => input.DebugEffects.Trails.Length,
            present: static (in Inputs input) => !input.DebugEffects.Trails.IsEmpty),
        Block.Of<khaoz_render_trail_sample>(KHAOZ_RENDER_BLOCK_TRAIL_SAMPLES,
            static (Span<byte> bytes, in Inputs input) => NativeEffectRows.WriteSamples(bytes, input.DebugEffects.TrailSamples),
            count: static (in Inputs input) => input.DebugEffects.TrailSamples.Length,
            present: static (in Inputs input) => !input.DebugEffects.Trails.IsEmpty),
        Block.Of<khaoz_render_overlay_mesh>(KHAOZ_RENDER_BLOCK_OVERLAY_MESHES,
            static (Span<byte> bytes, in Inputs input) => NativeEffectRows.WriteOverlays(bytes, input.DebugEffects.Overlays),
            count: static (in Inputs input) => input.DebugEffects.Overlays.Length,
            present: static (in Inputs input) => !input.DebugEffects.Overlays.IsEmpty),
        Block.Of<khaoz_render_particle>(KHAOZ_RENDER_BLOCK_PARTICLES,
            static (Span<byte> bytes, in Inputs input) => NativeParticleRows.Write(bytes, input.DebugEffects.Particles),
            count: static (in Inputs input) => input.DebugEffects.Particles.Length,
            present: static (in Inputs input) => !input.DebugEffects.Particles.IsEmpty),
        Block.Of<khaoz_render_textured_billboard>(KHAOZ_RENDER_BLOCK_TEXTURED_BILLBOARDS,
            static (Span<byte> bytes, in Inputs input) => NativeEffectRows.WriteTexturedBillboards(bytes, input.DebugEffects.TexturedBillboards),
            count: static (in Inputs input) => input.DebugEffects.TexturedBillboards.Length,
            present: static (in Inputs input) => !input.DebugEffects.TexturedBillboards.IsEmpty),
        Block.Of<khaoz_render_bone_matrix>(KHAOZ_RENDER_BLOCK_OUTLINE_BONES,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.AsBytes(input.Viewport.Highlights!.Bones).CopyTo(bytes),
            count: static (in Inputs input) => input.Viewport.Highlights!.Bones.Length,
            present: static (in Inputs input) => input.Viewport.Highlights is { HasSkinnedPart: true, Bones.IsEmpty: false }),
        Block.Of<khaoz_render_water_surface>(KHAOZ_RENDER_BLOCK_WATER_SURFACES,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.AsBytes(input.Water.Surfaces).CopyTo(bytes),
            count: static (in Inputs input) => input.Water.Surfaces.Length,
            present: static (in Inputs input) => !input.Water.Surfaces.IsEmpty),
        Block.Of<khaoz_render_interior_cut>(KHAOZ_RENDER_BLOCK_INTERIOR_CUT,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.Write(bytes, in input.Settings.InteriorCut),
            present: static (in Inputs input) => input.Settings.InteriorCut.field_key != 0),
        Block.Of<khaoz_render_foliage_uniforms>(KHAOZ_RENDER_BLOCK_FOLIAGE_UNIFORMS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.AsBytes(input.Viewport.Foliage!.Slots).CopyTo(bytes),
            count: static (in Inputs input) => input.Viewport.Foliage!.Slots.Length,
            present: static (in Inputs input) => input.Viewport.Foliage is not null),
        Block.Of<khaoz_render_foliage_draw>(KHAOZ_RENDER_BLOCK_FOLIAGE_DRAWS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.AsBytes(input.Viewport.Foliage!.Draws).CopyTo(bytes),
            count: static (in Inputs input) => input.Viewport.Foliage!.Draws.Length,
            present: static (in Inputs input) => input.Viewport.Foliage is { Draws.IsEmpty: false }),
        Block.Of<khaoz_render_foliage_draw>(KHAOZ_RENDER_BLOCK_FOLIAGE_CASTERS,
            static (Span<byte> bytes, in Inputs input) => MemoryMarshal.AsBytes(input.Viewport.Foliage!.Casters).CopyTo(bytes),
            count: static (in Inputs input) => input.Viewport.Foliage!.Casters.Length,
            present: static (in Inputs input) => input.Viewport.Foliage is { Casters.IsEmpty: false }),
    ];

    private BlockRevision<khaoz_render_post_settings> _postRevision;
    private BlockRevision<khaoz_render_quality_settings> _qualityRevision;
    private BlockRevision<khaoz_render_shadow_settings> _shadowRevision;
    private BlockRevision<khaoz_render_point_shadow_settings> _pointShadowRevision;
    private BlockRevision<khaoz_render_environment_settings> _environmentRevision;

    internal static int RegistryCount => Registry.Length;

    internal static int Select(Span<int> selected, in Inputs input)
    {
        int count = 0;
        for (int i = 0; i < Registry.Length; i++)
            if (Registry[i].Present?.Invoke(in input) ?? true)
                selected[count++] = i;
        return count;
    }

    internal static int Layout(Span<khaoz_render_packet_block> table, ReadOnlySpan<int> selected, int payloadOffset,
        in Inputs input)
    {
        int offset = payloadOffset;
        for (int i = 0; i < table.Length; i++)
        {
            ref readonly var entry = ref Registry[selected[i]];
            int count = entry.Count?.Invoke(in input) ?? 1;
            int bytes = checked(count * entry.Stride);
            offset = checked((offset + (entry.Alignment - 1)) / entry.Alignment * entry.Alignment);
            table[i] = new()
            {
                kind = (uint)entry.Kind,
                offset = (uint)offset,
                size = (uint)bytes,
                count = (uint)count,
                stride = (uint)entry.Stride,
            };
            offset = checked(offset + bytes);
        }
        return offset;
    }

    internal void Write(Span<byte> packet, Span<khaoz_render_packet_block> table, ReadOnlySpan<int> selected, in Inputs input)
    {
        int end = sizeof(khaoz_render_packet_header) + table.Length * sizeof(khaoz_render_packet_block);
        for (int i = 0; i < table.Length; i++)
        {
            ref readonly var entry = ref Registry[selected[i]];
            ref var block = ref table[i];
            int offset = (int)block.offset;
            int bytes = (int)block.size;
            packet[end..offset].Clear();
            entry.Write(packet.Slice(offset, bytes), in input);
            block.revision = entry.Revision?.Invoke(this, in input) ?? 0;
            end = offset + bytes;
        }
    }

    private static void WritePalette(Span<byte> bytes, ReadOnlySpan<Color> colors)
    {
        var entries = MemoryMarshal.Cast<byte, Vector4>(bytes);
        for (int i = 0; i < colors.Length; ++i)
            entries[i] = colors[i].ToVector4();
    }

    private static void WriteRigid(Span<byte> bytes, in Inputs input) => WriteRows(bytes, input.Draws);

    private static void WriteRows(Span<byte> bytes, ReadOnlySpan<NativeRigidDraw> draws)
    {
        var instances = MemoryMarshal.Cast<byte, khaoz_render_rigid_instance>(bytes);
        for (int i = 0; i < instances.Length; i++)
            instances[i] = PackRigid(in draws[i]);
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
        if (input.SkipMotionWrite) flags |= KHAOZ_RENDER_RIGID_SKIP_MOTION_WRITE;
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
