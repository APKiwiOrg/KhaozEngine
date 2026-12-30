using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_block_kind;
using static KhaozEngine.Native.Interop.khaoz_render_rigid_flags;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Tests.Render3D;

public sealed class NativeFramePacketTests
{
    [NativeFact]
    [Trait("NativeRendererGpu", "Required")]
    [Trait("GpuCandidate", "Required")]
    public unsafe void WriterRoundTripsThroughNativePrepare()
    {
        var desc = new khaoz_gpu_device_desc
        {
            size = (uint)sizeof(khaoz_gpu_device_desc),
            version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        ulong device;
        Assert.Equal((int)KHAOZ_OK, KhaozNative.khaoz_gpu_device_create(&desc, &device, null));
        try
        {
            var rendererDesc = new khaoz_render_renderer_desc
            {
                size = (uint)sizeof(khaoz_render_renderer_desc),
                version = KhaozNative.KHAOZ_RENDER_DESCRIPTOR_VERSION,
                device = device,
                backend = (uint)khaoz_gpu_backend.KHAOZ_GPU_BACKEND_VULKAN,
                host_color_count = 1,
                host_depth_format = KhaozNative.KHAOZ_RENDER_NO_DEPTH,
                host_sample_count = 1,
            };
            ulong renderer;
            Assert.Equal((int)KHAOZ_OK, KhaozNative.khaoz_render_renderer_create(&rendererDesc, &renderer, null));
            try
            {
                var writer = new NativeFramePacketWriter();
                var view = MakeView();
                var output = new NativeFrameViewInputs(10, 20, 640, 360, 1280, 720, new Vector3(129, 2, 3), true, 2.5f);
                var rigid = new RigidInstanceDraw(default, Matrix4x4.CreateTranslation(.25f, 2, 3))
                {
                    Motion = MotionKey.From(0xabc),
                    Tint = new Color(.25f, .5f, .75f, 1),
                    Material = new Material(new Color(.5f, 0, .25f), .125f, 64),
                    Dissolve = .5f,
                    DissolveEdgeWidth = .25f,
                    DissolveEdgeColor = new Color(0, .25f, 1),
                    DissolveComplement = .75f,
                    ShadowMobility = ShadowCasterMobility.Dynamic,
                    ShadowOnly = true,
                    CutInsideInteriors = true,
                };
                NativeRigidDraw[] draws = [new(41, rigid), new(42, rigid, new RenderAnchor(16777217, -9, 12))];
                ReadOnlySpan<byte> packet = writer.Write(in view, in output, draws);
                khaoz_render_prepare_results results;
                khaoz_render_refusal refusal;
                ulong digest;
                fixed (byte* bytes = packet)
                {
                    Assert.Equal((int)KHAOZ_OK,
                        KhaozNative.khaoz_render_prepare(renderer, bytes, (uint)packet.Length, &results, &refusal));
                    Assert.Equal((int)KHAOZ_OK,
                        KhaozNative.khaoz_render_packet_digest(bytes, (uint)packet.Length, &digest, &refusal));
                }
                Assert.Equal(writer.ComputeDigest(), digest);
                Assert.Equal(6u, results.block_count);
                Assert.Equal(2u, results.rigid_instance_count);

                var blocks = MemoryMarshal.Cast<byte, khaoz_render_packet_block>(
                    packet.Slice(sizeof(khaoz_render_packet_header), 6 * sizeof(khaoz_render_packet_block)));
                var packedView = MemoryMarshal.Read<khaoz_render_frame_view>(packet[(int)blocks[0].offset..]);
                Assert.Equal(view.AbsoluteViewProjection.M41, packedView.absolute_view_projection[12]);
                Assert.Equal(view.RenderOrigin.X, packedView.render_origin[0]);
                Assert.Equal(view.JitterClip.X, packedView.jitter_clip[0]);
                Assert.Equal(output.ViewportX, packedView.viewport_x);
                Assert.Equal(view.Width, packedView.internal_width);
                Assert.Equal(output.DisplayWidth, packedView.display_width);
                Assert.Equal(view.FrameIndex, packedView.frame_index);
                Assert.Equal(1u, packedView.camera_cut);
                Assert.Equal(output.EffectTimeSeconds, packedView.effect_time_seconds);

                var instances = MemoryMarshal.Cast<byte, khaoz_render_rigid_instance>(packet.Slice((int)blocks[4].offset, (int)blocks[4].size));
                uint commonFlags = (uint)(KHAOZ_RENDER_RIGID_CASTS_SHADOWS | KHAOZ_RENDER_RIGID_SHADOW_ONLY |
                    KHAOZ_RENDER_RIGID_DYNAMIC_SHADOW | KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS);
                Assert.Equal(commonFlags, instances[0].flags);
                Assert.Equal(commonFlags | (uint)KHAOZ_RENDER_RIGID_ANCHORED, instances[1].flags);
                Assert.Equal(draws[1].MeshKey, instances[1].mesh_key);
                Assert.Equal(draws[1].Anchor!.Value.X, instances[1].anchor_x);
                Assert.Equal(rigid.World.M41, instances[1].transform[12]);
                Assert.Equal(rigid.Motion.Value, instances[1].motion_key);
                Assert.Equal(rigid.Tint.B, instances[1].tint[2]);
                Assert.Equal(rigid.Material.Emissive.R, instances[1].emissive[0]);
                Assert.Equal(rigid.Material.Specular, instances[1].specular);
                Assert.Equal(rigid.Material.Shininess, instances[1].shininess);
                Assert.Equal(rigid.Dissolve, instances[1].dissolve);
                Assert.Equal(rigid.DissolveEdgeWidth, instances[1].dissolve_edge_width);
                Assert.Equal(rigid.DissolveEdgeColor.G, instances[1].dissolve_edge_color[1]);
                Assert.Equal(rigid.DissolveComplement, instances[1].dissolve_complement);
            }
            finally
            {
                KhaozNative.khaoz_render_renderer_destroy(renderer, null);
            }
        }
        finally
        {
            KhaozNative.khaoz_gpu_device_destroy(device, null);
        }
    }

    [Fact]
    public unsafe void WriterDigestIncludesEachBlockKindAndSize()
    {
        var writer = new NativeFramePacketWriter();
        var view = MakeView();
        var output = new NativeFrameViewInputs(0, 0, 640, 360, 1280, 720, Vector3.Zero, false, 0);
        var packet = writer.Write(in view, in output, []);
        ulong actual = writer.ComputeDigest();
        var header = MemoryMarshal.Read<khaoz_render_packet_header>(packet);
        var blocks = MemoryMarshal.Cast<byte, khaoz_render_packet_block>(packet.Slice(
            (int)header.header_size, (int)header.block_count * sizeof(khaoz_render_packet_block)));
        Span<byte> prefix = stackalloc byte[8];
        ulong expected = 14695981039346656037UL;

        foreach (var block in blocks)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(prefix, block.kind);
            BinaryPrimitives.WriteUInt32LittleEndian(prefix[4..], block.size);
            foreach (byte value in prefix)
                expected = unchecked((expected ^ value) * 1099511628211UL);
            foreach (byte value in packet.Slice((int)block.offset, (int)block.size))
                expected = unchecked((expected ^ value) * 1099511628211UL);
        }

        Assert.Equal(expected, actual);
    }

    [Fact]
    public unsafe void WriterEmitsTheP1BlockShapesInWireOrder()
    {
        var writer = new NativeFramePacketWriter();
        var view = MakeView();
        var output = new NativeFrameViewInputs(0, 0, 640, 360, 1280, 720, Vector3.Zero, false, 0);
        LineRenderer.LineVertex[] lines = [new(Vector3.Zero, Vector4.One), new(Vector3.UnitX, Vector4.One)];
        var packet = writer.Write(in view, in output, new NativeRigidDraw[1], lines: lines);
        var header = MemoryMarshal.Read<khaoz_render_packet_header>(packet);
        var blocks = MemoryMarshal.Cast<byte, khaoz_render_packet_block>(packet.Slice(
            (int)header.header_size, (int)header.block_count * sizeof(khaoz_render_packet_block)));
        (khaoz_render_block_kind Kind, uint Offset, uint Count, uint Stride)[] expected =
        [
            (KHAOZ_RENDER_BLOCK_FRAME_VIEW, 160, 1, 344),
            (KHAOZ_RENDER_BLOCK_POST_SETTINGS, 504, 1, 216),
            (KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS, 720, 1, 16),
            (KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES, 736, 1, 8),
            (KHAOZ_RENDER_BLOCK_RIGID_INSTANCES, 744, 1, 176),
            (KHAOZ_RENDER_BLOCK_DISPLAY_LINES, 920, 2, 28),
        ];

        Assert.Equal(expected.Length, blocks.Length);
        for (int i = 0; i < blocks.Length; i++)
        {
            var block = blocks[i];
            Assert.Equal(expected[i], ((khaoz_render_block_kind)block.kind, block.offset, block.count, block.stride));
        }
    }

    [Fact]
    public void OptionalShadowRowsPreserveDisplayLinesAndIndependentPresence()
    {
        var writer = new NativeFramePacketWriter();
        var view = MakeView();
        var output = new NativeFrameViewInputs(0, 0, 640, 360, 640, 360, Vector3.Zero, false, 0);
        var post = new PixelPostProcessSettings();
        var shadow = new khaoz_render_shadow_settings
        {
            requested_mode = (uint)ShadowMode.ShadowMap, resolution = 512,
        };
        var domain = new khaoz_render_shadow_capture { count = 1 };
        LineRenderer.LineVertex[] lines = [new(Vector3.Zero, Vector4.One), new(Vector3.UnitX, Vector4.One)];
        var settings = new NativeFrameSettings(post, shadow: in shadow, shadowCapture: in domain);
        var packet = writer.Write(in view, in output, [], in settings, lines: lines);
        var atlas = NativeFrameSettingsTests.Block(packet, KHAOZ_RENDER_BLOCK_SHADOW_SETTINGS);
        var capture = NativeFrameSettingsTests.Block(packet, KHAOZ_RENDER_BLOCK_SHADOW_CAPTURE);
        Assert.Equal(512u, MemoryMarshal.Read<khaoz_render_shadow_settings>(packet[(int)atlas.offset..]).resolution);
        Assert.Equal(1u, MemoryMarshal.Read<khaoz_render_shadow_capture>(packet[(int)capture.offset..]).count);
        CheckLines(packet);

        settings = new NativeFrameSettings(post, shadowCapture: in domain);
        packet = writer.Write(in view, in output, [], in settings, lines: lines);
        capture = NativeFrameSettingsTests.Block(packet, KHAOZ_RENDER_BLOCK_SHADOW_CAPTURE);
        Assert.Equal(1u, MemoryMarshal.Read<khaoz_render_shadow_capture>(packet[(int)capture.offset..]).count);
        Assert.Equal(7u, MemoryMarshal.Read<khaoz_render_packet_header>(packet).block_count);
        CheckLines(packet);

        void CheckLines(ReadOnlySpan<byte> bytes)
        {
            var lineBlock = NativeFrameSettingsTests.Block(bytes, KHAOZ_RENDER_BLOCK_DISPLAY_LINES);
            Assert.True(MemoryMarshal.AsBytes(lines.AsSpan()).SequenceEqual(
                bytes.Slice((int)lineBlock.offset, (int)lineBlock.size)));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(65)]
    public void PostPacketCarriesOnlyTheActiveBoundedPalette(int colors)
    {
        var view = MakeView();
        var output = new NativeFrameViewInputs(0, 0, 640, 360, 640, 360, Vector3.Zero, false, 0);
        var palette = new Color[colors];
        for (int i = 0; i < palette.Length; ++i)
            palette[i] = new Color(i / 128f, .5f, .75f, 1f);
        var post = new PixelPostProcessSettings { ActivePalette = new Palette("Wire colors", palette) };
        post.Bloom.Enabled = true;
        post.Bloom.Radius = 7;
        post.Bloom.Threshold = .75f;
        post.Bloom.Knee = .25f;
        post.Bloom.Intensity = .5f;
        var writer = new NativeFramePacketWriter();
        var settings = new NativeFrameSettings(post);
        var packet = writer.Write(in view, in output, [], in settings);
        ulong offDigest = writer.ComputeDigest();
        Assert.Equal(6u, MemoryMarshal.Read<khaoz_render_packet_header>(packet).block_count);

        post.Quantize = true;
        post.Dither = true;
        const ulong lookKey = (1UL << 35) | 7UL;
        settings = new NativeFrameSettings(post, gradeLookKey: lookKey);
        packet = writer.Write(in view, in output, [], in settings);
        Assert.NotEqual(offDigest, writer.ComputeDigest());
        var header = MemoryMarshal.Read<khaoz_render_packet_header>(packet);
        var packedPost = NativeFrameSettingsTests.Block(packet, KHAOZ_RENDER_BLOCK_POST_SETTINGS);
        var bytes = packet.Slice((int)packedPost.offset, (int)packedPost.size);
        Assert.Equal(216, bytes.Length);
        Assert.Equal(lookKey, BinaryPrimitives.ReadUInt64LittleEndian(bytes[152..]));
        Assert.Equal(post.Bloom.Threshold, BinaryPrimitives.ReadSingleLittleEndian(bytes[160..]));
        Assert.Equal(post.Bloom.Knee, BinaryPrimitives.ReadSingleLittleEndian(bytes[164..]));
        Assert.Equal(post.Bloom.Intensity, BinaryPrimitives.ReadSingleLittleEndian(bytes[168..]));
        Assert.Equal((uint)post.Bloom.Radius, BinaryPrimitives.ReadUInt32LittleEndian(bytes[172..]));
        var flags = (khaoz_render_post_flags)BinaryPrimitives.ReadUInt32LittleEndian(bytes[128..]);
        const khaoz_render_post_flags effects = khaoz_render_post_flags.KHAOZ_RENDER_POST_BLOOM |
            khaoz_render_post_flags.KHAOZ_RENDER_POST_QUANTIZE | khaoz_render_post_flags.KHAOZ_RENDER_POST_DITHER;
        Assert.Equal(effects, flags & effects);
        if (colors == 0)
        {
            Assert.Equal(6u, header.block_count);
            return;
        }

        Assert.Equal(7u, header.block_count);
        var block = NativeFrameSettingsTests.Block(packet, KHAOZ_RENDER_BLOCK_PALETTE);
        Assert.Equal((uint)Math.Min(colors, 64), block.count);
        Assert.Equal(16u, block.stride);
        var rgba = MemoryMarshal.Cast<byte, Vector4>(packet.Slice((int)block.offset, (int)block.size));
        Assert.Equal(palette[0].ToVector4(), rgba[0]);
        Assert.Equal(palette[(int)block.count - 1].ToVector4(), rgba[^1]);
    }

    [Fact]
    public void PointLightRowsCarryAnchoredShadowRequestsInSubmissionOrder()
    {
        var writer = new NativeFramePacketWriter();
        var view = MakeView();
        var output = new NativeFrameViewInputs(0, 0, 640, 360, 640, 360, Vector3.Zero, false, 0);
        Vector3 local = new(.25f, 2f, -.375f);
        var shadow = LightShadow.Static(-42, .5f).WithExclusionBox(-Vector3.One, Vector3.One);
        ModelRenderer.PointLightData[] submitted =
        [
            new() { PosRadius = new(1, 2, 3, 4), ColorIntensity = new(.5f, .25f, 1, 2) },
            new() { PosRadius = new(16777216, 2, 0, 5), ColorIntensity = new(0, .25f, .5f, 3),
                Anchor = new RenderAnchor(16777217, -9, 12), LocalPosition = local, LocalShadow = shadow },
        ];
        var cluster = new khaoz_render_point_cluster_view { has_inverse = 1, fused_transforms = 1 };
        cluster.camera_forward[2] = -1;
        cluster.inverse_raster_view_projection[0] = -2;
        cluster.perspective_log_range = 0.693147182f;
        cluster.perspective_split_depths[11] = 1.41421354f;

        var point = new khaoz_render_point_shadow_settings { enabled = 1, face_resolution = 64,
            row_floor = 3, projection_scale = 1f };
        var settings = new NativeFrameSettings(new PixelPostProcessSettings(), pointShadow: in point);
        var packet = writer.Write(in view, in output, [], in settings, lights: submitted, pointClusterView: in cluster);
        ulong digest = writer.ComputeDigest();
        var stream = NativeFrameSettingsTests.Block(packet, KHAOZ_RENDER_BLOCK_POINT_LIGHTS);
        var clusterBlock = NativeFrameSettingsTests.Block(packet, KHAOZ_RENDER_BLOCK_POINT_CLUSTER_VIEW);
        Assert.Equal((2u, 104u, 208u), (stream.count, stream.stride, stream.size));
        Assert.Equal((1u, 184u), (clusterBlock.count, clusterBlock.stride));
        var lights = MemoryMarshal.Cast<byte, khaoz_render_point_light>(packet.Slice((int)stream.offset, (int)stream.size));
        Assert.Equal(submitted[0].PosRadius, MemoryMarshal.Read<Vector4>(MemoryMarshal.AsBytes<float>(lights[0].position_radius)));
        Assert.Equal(submitted[0].ColorIntensity, MemoryMarshal.Read<Vector4>(MemoryMarshal.AsBytes<float>(lights[0].color_intensity)));
        Assert.Equal(0u, lights[0].flags);
        Assert.Equal(new Vector4(local, 5), MemoryMarshal.Read<Vector4>(MemoryMarshal.AsBytes<float>(lights[1].position_radius)));
        Assert.Equal((16777217L, -9L, 12L), (lights[1].anchor_x, lights[1].anchor_y, lights[1].anchor_z));
        Assert.Equal(1u, lights[1].flags);
        Assert.Equal(-42L, lights[1].shadow_key);
        Assert.Equal((uint)LightShadowMode.Static, lights[1].shadow_mode);
        Assert.Equal(.5f, lights[1].near_radius);
        Assert.Equal(shadow.ExclusionMin, MemoryMarshal.Read<Vector3>(MemoryMarshal.AsBytes<float>(lights[1].exclusion_min)));
        Assert.Equal(shadow.ExclusionMax, MemoryMarshal.Read<Vector3>(MemoryMarshal.AsBytes<float>(lights[1].exclusion_max)));
        var packedView = MemoryMarshal.Read<khaoz_render_point_cluster_view>(packet[(int)clusterBlock.offset..]);
        Assert.Equal(1u, packedView.has_inverse);
        var pointBlock = NativeFrameSettingsTests.Block(packet, KHAOZ_RENDER_BLOCK_POINT_SHADOW_SETTINGS);
        Assert.Equal((1u, 48u), (pointBlock.count, pointBlock.stride));
        var packedPoint = MemoryMarshal.Read<khaoz_render_point_shadow_settings>(packet[(int)pointBlock.offset..]);
        Assert.Equal((1u, 64u, 3u), (packedPoint.enabled, packedPoint.face_resolution, packedPoint.row_floor));
        Assert.Equal(1u, packedView.fused_transforms);
        Assert.Equal(-2f, packedView.inverse_raster_view_projection[0]);
        Assert.Equal(-1f, packedView.camera_forward[2]);
        Assert.Equal(.693147182f, packedView.perspective_log_range);
        Assert.Equal(1.41421354f, packedView.perspective_split_depths[11]);

        Array.Reverse(submitted);
        writer.Write(in view, in output, [], in settings, lights: submitted, pointClusterView: in cluster);
        Assert.NotEqual(digest, writer.ComputeDigest());
    }

    [Fact]
    public void QueuedRigidRowsReachThePacketInOrderWithTheirVisibility()
    {
        using var rig = new MotionTestScene();
        Scene3D scene = rig.Scene;
        scene.EnableManagedFrameDigestCapture();
        scene.InteriorCut = InteriorCutShadowTests.Field();
        MeshHandle box = scene.LoadMesh(MeshPrimitives.Box()), ball = scene.LoadMesh(MeshPrimitives.Sphere(.5f, 6, 8));
        MeshHandle stale = scene.LoadMesh(MeshPrimitives.Box());
        Matrix4x4 near = Matrix4x4.CreateRotationY(.3f), far = Matrix4x4.CreateTranslation(400f, 1f, 2f);
        var anchor = new RenderAnchor(1, -1, 2);
        var dissolving = new RigidInstanceDraw(ball, near)
        {
            Tint = new Color(.25f, .5f, .75f), Material = new Material(new Color(.5f, 0f, .25f), .125f, 64f),
            Dissolve = .4f, DissolveEdgeWidth = .1f, DissolveEdgeColor = new Color(0f, .25f, 1f), DissolveComplement = .75f,
            InvertShadowDissolve = true, ShadowMobility = ShadowCasterMobility.Dynamic,
        };
        // Motion starts before the last two rows, so a keyed row before them leaves no motion.
        NativeRigidDraw[] expected =
        [
            Row(new(box, near)),
            Row(new(box, far), mainPassCulled: true),
            Row(new(box, far) { CastsShadows = false }, earlyCulled: true),
            Row(new(ball, near) { CastsShadows = false }),
            Row(new(ball, far), mainPassCulled: true),
            Row(new(stale, far)),
            Row(new(stale, far) { CastsShadows = false }),
            Row(new(new MeshHandle(stale.Index, -1), far) { CastsShadows = false }),
            Row(new(box, far) { ShadowOnly = true, Motion = MotionKey.From(1) }),
            Row(dissolving),
            Row(dissolving with { World = far, Motion = MotionKey.From(2) }, mainPassCulled: true, skipMotionWrite: true),
            Row(new(box, Matrix4x4.Identity) { CutInsideInteriors = true }),
            Row(new(box, near) { Motion = MotionKey.From(3) }, skipMotionWrite: true),
            Row(new(box, near) { Motion = MotionKey.From(4) }),
            Row(new(ball, near) { Motion = MotionKey.From(5) }) with { Anchor = anchor },
        ];

        scene.Begin();
        for (int i = 0; i < expected.Length; i++)
        {
            scene.ForceTemporalForTests = i >= expected.Length - 2;
            if (expected[i].Anchor is { } at) scene.DrawAnchored(expected[i].Draw, at);
            else scene.Draw(expected[i].Draw);
        }
        scene.UnloadMesh(stale);
        scene.LatchFrameView(MotionTestScene.Width, MotionTestScene.Height);

        var view = MakeView();
        var output = new NativeFrameViewInputs(0, 0, 640, 360, 640, 360, Vector3.Zero, false, 0);
        string[] queued = Rows(scene.LastManagedFramePacket);
        Assert.Equal(Rows(new NativeFramePacketWriter().Write(in view, in output, expected)), queued);

        // Both sides share one packing, so the row with every value is also held to the values themselves.
        var packed = MemoryMarshal.Read<khaoz_render_rigid_instance>(
            Convert.FromHexString(queued[Array.FindIndex(expected, row => row.Draw.Dissolve > 0f)]));
        Assert.Equal(KHAOZ_RENDER_RIGID_CASTS_SHADOWS | KHAOZ_RENDER_RIGID_INVERT_SHADOW_DISSOLVE | KHAOZ_RENDER_RIGID_DYNAMIC_SHADOW,
            (khaoz_render_rigid_flags)packed.flags);
        Assert.Equal((.125f, 64f, .4f, .1f, .75f),
            (packed.specular, packed.shininess, packed.dissolve, packed.dissolve_edge_width, packed.dissolve_complement));
        Assert.Equal([.25f, .5f, .75f, 1f], ((ReadOnlySpan<float>)packed.tint).ToArray());
        Assert.Equal([.5f, 0f, .25f, 1f], ((ReadOnlySpan<float>)packed.emissive).ToArray());
        Assert.Equal([0f, .25f, 1f, 1f], ((ReadOnlySpan<float>)packed.dissolve_edge_color).ToArray());

        static NativeRigidDraw Row(RigidInstanceDraw draw, bool earlyCulled = false, bool mainPassCulled = false,
            bool skipMotionWrite = false) =>
            new(NativeSceneAssets.MeshKey(draw.Mesh), draw, null, earlyCulled, mainPassCulled, skipMotionWrite);

        static string[] Rows(ReadOnlySpan<byte> packet)
        {
            var block = NativeFrameSettingsTests.Block(packet, KHAOZ_RENDER_BLOCK_RIGID_INSTANCES);
            var rows = new string[block.count];
            for (int i = 0; i < rows.Length; i++)
                rows[i] = Convert.ToHexString(packet.Slice((int)(block.offset + i * block.stride), (int)block.stride));
            return rows;
        }
    }

    [Fact]
    public void WarmWriterAllocatesNoManagedBytes()
    {
        var writer = new NativeFramePacketWriter();
        var view = MakeView();
        var output = new NativeFrameViewInputs(0, 0, 640, 360, 1280, 720, Vector3.Zero, false, 0);
        var draws = new NativeRigidDraw[32];
        var post = new PixelPostProcessSettings { CelBands = 4, Outline = true };
        var settings = new NativeFrameSettings(post);
        var features = new NativeFrameFeatures();
        features.Add(NativeRendererFeature.Dissolve);
        LineRenderer.LineVertex[] lines =
            [new(Vector3.Zero, Vector4.One), new(Vector3.UnitX, Vector4.One)];
        FillRenderer.FillVertex[] fills =
            [new(Vector3.Zero, Vector4.One), new(Vector3.UnitX, Vector4.One), new(Vector3.UnitZ, Vector4.One)];
        Scene3D.BillboardItem[] sprites = [new() { Center = Vector3.Zero, Size = .3f, Color = Vector4.One }];
        Scene3D.BeamItem[] beams = [new() { B = Vector3.UnitX, Width = .3f, CoreColor = Vector4.One }];
        Scene3D.TrailItem[] trails = [new() { Count = 2, Style = TrailStyle.Default }];
        TrailSample[] samples = [new(Vector3.Zero, .3f, .5f), new(Vector3.UnitX, .2f, 1f)];
        (MeshHandle, Matrix4x4)[] overlays = [(new MeshHandle(0), Matrix4x4.Identity)];
        Scene3D.TexturedBillboardItem[] textured = [new() { TexIndex = 0, Size = .3f, Color = Vector4.One }];
        ParticleSprite[] particles = [new() { Position = Vector3.UnitY, Size = .3f, Color = Color.White,
            Flipbook = new ParticleFlipbook(new Scene3D.TextureHandle(1), 3, 2, Loop: true) }];
        var effects = new NativeDebugEffects(fills, lines, new NativeBillboards(sprites, sprites), beams, trails, samples,
            overlays: overlays, texturedBillboards: textured, particles: particles);
        var composed = new List<Matrix4x4> { Matrix4x4.Identity, Matrix4x4.Identity };
        var skins = new NativeSkinStream();
        var skinned = output with { Skins = skins, MissedSkins = skins };
        FillSkins();

        writer.Write(in view, in skinned, draws, in settings, features, lines, debugEffects: effects);
        ulong populatedDigest = writer.ComputeDigest();
        writer.Write(in view, in output, [], in settings);
        ulong emptyDigest = writer.ComputeDigest();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 16; i++)
        {
            if ((i & 1) == 0)
                writer.Write(in view, in output, [], in settings);
            else
            {
                FillSkins();
                writer.Write(in view, in skinned, draws, in settings, features, lines, debugEffects: effects);
            }
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(emptyDigest, populatedDigest);
        Assert.Equal(populatedDigest, writer.ComputeDigest());

        void FillSkins()
        {
            skins.Begin(composed);
            for (int i = 0; i < 8; i++)
                skins.Add(new SkinnedSceneInstances.Instance(default, Matrix4x4.Identity, Color.White, Material.None), 0, 2, false, false);
        }
    }

    private static FrameView MakeView()
    {
        var view = Matrix4x4.CreateTranslation(-1, -2, -3);
        var projection = Matrix4x4.CreateOrthographic(20, 10, 1, 100);
        var absoluteViewProjection = Matrix4x4.CreateTranslation(-128, 0, 0) * view * projection;
        return new FrameView(view, projection, view * projection, absoluteViewProjection,
            new Vector3(128, 0, 0), 640, 360, 5, new Vector2(.25f, -.125f));
    }
}
