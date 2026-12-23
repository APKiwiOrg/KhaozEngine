using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_block_kind;
using static KhaozEngine.Native.Interop.khaoz_render_quality_flags;

namespace KhaozEngine.Tests.Render3D;

public sealed class NativeFrameSettingsTests
{
    [Fact]
    public void SettingsTrackIndependentByteRevisions()
    {
        using var harness = new MotionTestScene();
        var scene = harness.Scene;
        scene.EnableManagedFrameDigestCapture();
        scene.Post.LightDirection = new Vector3(3, -4, 0);
        scene.Post.FillLightDirection = new Vector3(0, 0, -12);
        scene.Post.OutlineColor = new Color(.25f, .5f, .75f, 1f);
        scene.Post.CelBands = 6;
        scene.Post.Hdr.Exposure = .25f;
        scene.Post.Sky.Enabled = true;

        ReadOnlySpan<byte> packet = Capture(scene);
        var post = Block(packet, KHAOZ_RENDER_BLOCK_POST_SETTINGS);
        var quality = Block(packet, KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS);
        var environment = Block(packet, KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS);
        Assert.Equal((1u, 792u, 792u), (environment.count, environment.size, environment.stride));
        var settings = MemoryMarshal.Read<khaoz_render_post_settings>(packet[(int)post.offset..]);
        Assert.Equal(.6f, settings.key_direction[0]);
        Assert.Equal(-.8f, settings.key_direction[1]);
        Assert.Equal(-1f, settings.fill_direction[2]);
        Assert.Equal(.75f, settings.outline_color[2]);
        Assert.Equal(6, settings.cel_bands);
        Assert.Equal(.25f, settings.exposure);
        Assert.Equal((uint)RenderScale.FixedInternal,
            MemoryMarshal.Read<khaoz_render_quality_settings>(packet[(int)quality.offset..]).render_scale);

        packet = Capture(scene);
        Assert.Equal(post.revision, Block(packet, KHAOZ_RENDER_BLOCK_POST_SETTINGS).revision);
        Assert.Equal(quality.revision, Block(packet, KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS).revision);
        Assert.Equal(environment.revision, Block(packet, KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS).revision);

        scene.Post.Hdr.Exposure = .5f;
        packet = Capture(scene);
        Assert.Equal(post.revision + 1, Block(packet, KHAOZ_RENDER_BLOCK_POST_SETTINGS).revision);
        Assert.Equal(quality.revision, Block(packet, KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS).revision);

        scene.Post.Pixelated = true;
        packet = Capture(scene);
        var updated = Block(packet, KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS);
        Assert.Equal(post.revision + 1, Block(packet, KHAOZ_RENDER_BLOCK_POST_SETTINGS).revision);
        Assert.Equal(quality.revision + 1, updated.revision);
        Assert.Equal(1u, MemoryMarshal.Read<khaoz_render_quality_settings>(packet[(int)updated.offset..]).pixelated);
        Assert.Equal(environment.revision, Block(packet, KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS).revision);

        scene.Post.Sky.HorizonColor = new Color(.17f, .32f, .69f, 1f);
        packet = Capture(scene);
        uint environmentRevision = Block(packet, KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS).revision;
        Assert.Equal(environment.revision + 1, environmentRevision);
        Assert.Equal(post.revision + 1, Block(packet, KHAOZ_RENDER_BLOCK_POST_SETTINGS).revision);
        Assert.Equal(updated.revision, Block(packet, KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS).revision);
        Assert.Equal(environmentRevision, Block(Capture(scene), KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS).revision);

        scene.Post.Background = BackgroundMode.Solid;
        scene.Post.IndirectDiffuse = IndirectDiffuseMode.Directional;
        scene.Post.AmbientIrradiance = IrradianceSH.SkyAndGround(new(.2f, .5f, .9f), new(.25f, .1f, .4f));
        packet = Capture(scene);
        var authored = Block(packet, KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS);
        var lighting = MemoryMarshal.Read<khaoz_render_environment_settings>(packet[(int)authored.offset..]);
        Assert.Equal(0u, lighting.flags);
        ReadOnlySpan<float> coefficients = lighting.sample.irradiance_rgb;
        Assert.Equal(scene.Post.AmbientIrradiance, new IrradianceSH(MemoryMarshal.Cast<float, Vector3>(coefficients)));
        scene.Post.AmbientIrradiance = default;
        Assert.Equal(authored.revision + 1, Block(Capture(scene), KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS).revision);
    }

    [Fact]
    public void ResolvedOutputChoicesChangeTheQualityPayloadAndItsRevision()
    {
        using var harness = new MotionTestScene();
        var scene = harness.Scene;
        scene.EnableManagedFrameDigestCapture();
        var before = Block(Capture(scene), KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS);

        scene.Post.Quality.AntiAliasing = AntiAliasing.Fxaa;
        scene.Post.MipFilterFixedInternalDownscale = true;
        var packet = Capture(scene);
        var after = Block(packet, KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS);
        Assert.Equal(before.revision + 1, after.revision);
        var quality = MemoryMarshal.Read<khaoz_render_quality_settings>(packet.Slice((int)after.offset, (int)after.size));
        Assert.Equal(1u, quality.sample_count);
        Assert.Equal((uint)(KHAOZ_RENDER_QUALITY_FXAA | KHAOZ_RENDER_QUALITY_MIP_DOWNSAMPLE), quality.flags);
        Assert.Equal(after.revision, Block(Capture(scene), KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS).revision);
    }

    [Fact]
    public void DisplayLinesRetainRenderRelativeEndpointsAndSeparateDisplaySize()
    {
        using var harness = new MotionTestScene();
        var scene = harness.Scene;
        scene.EnableManagedFrameDigestCapture();
        scene.RenderOrigin = new Vector3(128, 0, -128);
        scene.Begin();
        var color = new Color(.25f, .5f, .75f, .5f);
        scene.DebugLine(new Vector3(129, 2, -125), new Vector3(132, 5, -122), color);
        scene.LatchFrameView(480, 320);
        var packet = scene.LastManagedFramePacket;

        var view = Block(packet, KHAOZ_RENDER_BLOCK_FRAME_VIEW);
        var frame = MemoryMarshal.Read<khaoz_render_frame_view>(packet[(int)view.offset..]);
        Assert.Equal(1600, frame.internal_width);
        Assert.Equal(900, frame.internal_height);
        Assert.Equal(480, frame.display_width);
        Assert.Equal(320, frame.display_height);

        var block = Block(packet, KHAOZ_RENDER_BLOCK_DISPLAY_LINES);
        Assert.Equal(28u, block.stride);
        var lines = MemoryMarshal.Cast<byte, LineRenderer.LineVertex>(
            packet.Slice((int)block.offset, (int)block.size));
        Assert.Equal(2, lines.Length);
        Assert.Equal(new Vector3(1, 2, 3), lines[0].Position);
        Assert.Equal(new Vector3(4, 5, 6), lines[1].Position);
        Assert.Equal(color.ToVector4(), lines[0].Color);
        Assert.Equal(color.ToVector4(), lines[1].Color);
        Assert.Equal(0u, Block(Capture(scene), KHAOZ_RENDER_BLOCK_DISPLAY_LINES).count);
    }

    [Fact]
    public void ScreenEffectPacketsKeepAbsolutePositionsAndExplicitResets()
    {
        using var harness = new MotionTestScene();
        var scene = harness.Scene;
        scene.EnableManagedFrameDigestCapture();
        scene.RenderOrigin = new Vector3(32f, 0f, 0f);
        scene.DistortionQuality = DistortionQuality.Reduced;
        var transition = new CameraDissolve();
        scene.ScreenTransition = transition;
        transition.Begin();
        scene.Begin();
        scene.DrawDistortion(new() { Position = new(37f, 1f, 0f), Strength = -.5f });
        scene.DrawDistortion(new() { Position = new(45f, 2f, 0f), Strength = .25f });
        scene.LatchFrameView(480, 320);

        var packet = scene.LastManagedFramePacket;
        var stream = Block(packet, KHAOZ_RENDER_BLOCK_DISTORTION_SPRITES);
        var sprites = MemoryMarshal.Cast<byte, khaoz_render_distortion_sprite>(
            packet.Slice((int)stream.offset, (int)stream.size));
        Assert.Equal(2, sprites.Length);
        Assert.Equal((37f, -.5f), (sprites[0].position[0], sprites[0].strength));
        Assert.Equal((45f, .25f), (sprites[1].position[0], sprites[1].strength));
        var field = Block(packet, KHAOZ_RENDER_BLOCK_DISTORTION_SETTINGS);
        Assert.Equal(4u, MemoryMarshal.Read<khaoz_render_distortion_settings>(packet[(int)field.offset..]).divisor);
        var overlay = ReadTransition(packet);
        Assert.Equal((1u, (uint)ScreenTransitionStyle.FrozenCrossfade, 1f),
            (overlay.active, overlay.style, overlay.cover));
        scene.ClearScreenTransition();
        scene.ScreenTransition = transition;
        Assert.NotEqual(overlay.reset_generation, ReadTransition(Capture(scene)).reset_generation);

        static khaoz_render_transition_settings ReadTransition(ReadOnlySpan<byte> bytes)
        {
            var block = Block(bytes, KHAOZ_RENDER_BLOCK_TRANSITION_SETTINGS);
            return MemoryMarshal.Read<khaoz_render_transition_settings>(bytes[(int)block.offset..]);
        }
    }

    [Fact]
    public void BlobRequestsTravelRawAndOnlyForTheBlobTier()
    {
        using var harness = new MotionTestScene();
        var scene = harness.Scene;
        scene.EnableManagedFrameDigestCapture();
        scene.RenderOrigin = new Vector3(32f, 0f, 0f);
        scene.Post.Quality.Shadows.Mode = ShadowMode.Blob;
        scene.DecalQuality = GroundDecalQuality.Reduced;
        var packet = Queue();
        var stream = Block(packet, KHAOZ_RENDER_BLOCK_SHADOW_BLOBS);
        var row = MemoryMarshal.Read<khaoz_render_shadow_blob>(packet[(int)stream.offset..]);
        Assert.Equal((37f, 9f, .5f), (row.position[0], row.position[1], row.position[2]));
        Assert.Equal((.25f, 1.5f, 2f, 8f), (row.ground_y, row.radius, row.strength, row.height_above_ground));
        var settings = Block(packet, KHAOZ_RENDER_BLOCK_DECAL_SETTINGS);
        Assert.Equal((uint)khaoz_render_decal_quality.KHAOZ_RENDER_DECAL_REDUCED,
            MemoryMarshal.Read<khaoz_render_decal_settings>(packet[(int)settings.offset..]).quality);

        scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
        packet = Queue();
        Assert.False(Contains(packet, KHAOZ_RENDER_BLOCK_SHADOW_BLOBS));
        Assert.False(Contains(packet, KHAOZ_RENDER_BLOCK_DECAL_SETTINGS));

        ReadOnlySpan<byte> Queue()
        {
            scene.Begin();
            scene.AddShadowBlob(new ShadowBlob(new Vector3(37f, 9f, .5f), .25f, 1.5f, 2f, 8f));
            scene.LatchFrameView(480, 320);
            return scene.LastManagedFramePacket;
        }

        static bool Contains(ReadOnlySpan<byte> packet, khaoz_render_block_kind kind)
        {
            foreach (var block in Blocks(packet))
                if (block.kind == (uint)kind) return true;
            return false;
        }
    }

    internal static khaoz_render_packet_block Block(ReadOnlySpan<byte> packet, khaoz_render_block_kind kind)
    {
        foreach (var block in Blocks(packet))
            if (block.kind == (uint)kind) return block;
        throw new InvalidOperationException($"Missing frame block {kind}.");
    }

    internal static unsafe ReadOnlySpan<khaoz_render_packet_block> Blocks(ReadOnlySpan<byte> packet)
    {
        var header = MemoryMarshal.Read<khaoz_render_packet_header>(packet);
        return MemoryMarshal.Cast<byte, khaoz_render_packet_block>(packet.Slice(
            (int)header.header_size, (int)header.block_count * sizeof(khaoz_render_packet_block)));
    }

    private static ReadOnlySpan<byte> Capture(Scene3D scene)
    {
        scene.Begin();
        scene.LatchFrameView(480, 320);
        return scene.LastManagedFramePacket;
    }
}
