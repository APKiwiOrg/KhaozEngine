using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class PostPassPixelGpuTests
{
    const int Width = 64, Height = 64;

    [GpuFact]
    public void Quantize_writes_only_palette_colours()
    {
        var palette = new Palette("Test", [Palette.Hex(0x223344), Palette.Hex(0x5789AB), Palette.Hex(0xBD9158)]);
        var paletteRgb = palette.Colors.Select(Rgb8).ToHashSet();
        var (source, quantized) = CapturePalette(palette, dither: false);

        Assert.Equal(255, quantized[PixelOffset(Width / 2, Height / 2) + 3]);
        Assert.Equal(0, quantized[3]);
        List<int> opaque = [];
        for (int i = 0; i < quantized.Length; i += 4)
        {
            Assert.Equal(source[i + 3], quantized[i + 3]);
            if (quantized[i + 3] == 255) opaque.Add(i);
        }

        Assert.NotEmpty(opaque);
        Assert.Contains(opaque, i => !paletteRgb.Contains(RgbAt(source, i)));
        Assert.All(opaque, i => Assert.Contains(RgbAt(quantized, i), paletteRgb));
    }

    [GpuFact]
    public void Dither_splits_a_flat_midtone_between_two_palette_colours()
    {
        var palette = new Palette("Test", [Color.Black, Color.White]);
        var (source, dithered) = CapturePalette(palette, dither: true);
        var expected = palette.Colors.Select(Rgb8).ToHashSet();
        HashSet<(byte R, byte G, byte B)> observed = [];

        for (int y = Height / 2 - 2; y < Height / 2 + 2; y++)
        for (int x = Width / 2 - 2; x < Width / 2 + 2; x++)
        {
            int i = PixelOffset(x, y);
            Assert.Equal(255, source[i + 3]);
            Assert.Equal(255, dithered[i + 3]);
            Assert.InRange(source[i], 127, 128);
            Assert.Equal((source[i], source[i], source[i]), RgbAt(source, i));
            observed.Add(RgbAt(dithered, i));
        }

        Assert.True(observed.SetEquals(expected));
    }

    [GpuFact]
    public void A_hard_blink_at_half_cover_blends_the_fill_over_the_frame()
    {
        Color color = new(0.8f, 0.4f, 0.2f, 1f);
        byte[][] images = new byte[2][];
        Render3DSnapshot.CaptureSequence(Width, Height, scene =>
        {
            ConfigureTransitionScene(scene);
            scene.Post.BackgroundColor = color;
        }, (scene, frame) =>
        {
            if (frame == 0) return;
            var blink = new HardBlink(coverSeconds: 1f, color: Color.Black);
            blink.Begin();
            blink.Update(0.5f, destinationReady: false);
            scene.ScreenTransition = blink;
        }, frames: images.Length, (frame, image) => images[frame] = image.Rgba);

        var (r, g, b) = Rgb8(color);
        Assert.Equal(Width * Height * 4, images[0].Length);
        for (int i = 0; i < images[0].Length; i += 4)
        {
            Assert.Equal((r, g, b), RgbAt(images[0], i));
            AssertRgbNear(images[1], i, r * 0.5f, g * 0.5f, b * 0.5f);
        }
    }

    [GpuFact]
    public void A_camera_dissolve_draws_the_frozen_frame_upright_at_its_cover()
    {
        MeshHandle marker = default;
        byte[][] images = new byte[2][];
        Render3DSnapshot.CaptureSequence(Width, Height, scene =>
        {
            ConfigureTransitionScene(scene);
            marker = scene.LoadMesh(MeshPrimitives.Box());
        }, (scene, frame) =>
        {
            if (frame == 0)
            {
                scene.Post.BackgroundColor = new Color(1f, 0f, 0f, 1f);
                scene.Draw(marker, Matrix4x4.CreateScale(0.35f) * Matrix4x4.CreateTranslation(0f, 0.6f, 0f),
                    Color.Black, Material.Glowing(new Color(0f, 1f, 0f, 1f)));
                return;
            }

            scene.Post.BackgroundColor = new Color(0f, 0f, 1f, 1f);
            var dissolve = new CameraDissolve(holdTimeoutSeconds: 0f, revealSeconds: 1f);
            dissolve.Begin();
            dissolve.Update(0f, destinationReady: true);
            dissolve.Update(0.75f, destinationReady: true);
            scene.ScreenTransition = dissolve;
        }, frames: images.Length, (frame, image) => images[frame] = image.Rgba);

        byte[] frozen = images[0], blended = images[1];
        Assert.Equal(Width * Height * 4, frozen.Length);
        Assert.Equal(((byte)255, (byte)0, (byte)0), RgbAt(frozen, 0));
        var markerRows = Enumerable.Range(0, Height)
            .Where(y => Enumerable.Range(0, Width).Any(x => frozen[PixelOffset(x, y) + 1] > 0)).ToArray();
        Assert.NotEmpty(markerRows);
        Assert.All(markerRows, y => Assert.InRange(y, 0, Height / 2 - 1));

        for (int i = 0; i < frozen.Length; i += 4)
            AssertRgbNear(blended, i, frozen[i] * 0.25f, frozen[i + 1] * 0.25f, frozen[i + 2] * 0.25f + 255 * 0.75f);
    }

    static void ConfigureTransitionScene(Scene3D scene)
    {
        scene.CameraOverride = new FlyCamera3D { Position = new Vector3(0, 0, -3) };
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Post.Background = BackgroundMode.Solid;
        scene.Post.Hdr.Enabled = false;
        scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
    }

    static void AssertRgbNear(byte[] image, int offset, float r, float g, float b)
    {
        AssertChannel(image[offset], r);
        AssertChannel(image[offset + 1], g);
        AssertChannel(image[offset + 2], b);

        static void AssertChannel(byte actual, float expected)
        {
            int rounded = (int)MathF.Round(expected);
            Assert.InRange((int)actual, rounded - 1, rounded + 1);
        }
    }

    static (byte[] Source, byte[] Quantized) CapturePalette(Palette palette, bool dither)
    {
        MeshHandle box = default;
        byte[][] images = new byte[2][];
        Material material = dither ? Material.Glowing(new Color(0.5f, 0.5f, 0.5f, 1f)) : Material.None;
        Color tint = dither ? Color.Black : new Color(0.63f, 0.42f, 0.26f, 1f);
        Render3DSnapshot.CaptureSequence(Width, Height, scene =>
        {
            scene.CameraOverride = new FlyCamera3D { Position = new Vector3(0, 0, -3) };
            scene.Post.RenderScale = RenderScale.MatchViewport;
            scene.Post.Background = BackgroundMode.Solid;
            scene.Post.TransparentBackground = true;
            scene.Post.Hdr.Enabled = false;
            scene.Post.Pixelated = true;
            scene.Post.ActivePalette = palette;
            scene.Post.Dither = dither;
            box = scene.LoadMesh(MeshPrimitives.Box());
        }, (scene, frame) =>
        {
            scene.Post.Quantize = frame == 1;
            scene.Draw(box, Matrix4x4.Identity, tint, material);
        }, frames: images.Length, (frame, image) => images[frame] = image.Rgba);
        return (images[0], images[1]);
    }

    static int PixelOffset(int x, int y) => (y * Width + x) * 4;

    static (byte R, byte G, byte B) RgbAt(byte[] rgba, int offset) =>
        (rgba[offset], rgba[offset + 1], rgba[offset + 2]);

    static (byte R, byte G, byte B) Rgb8(Color color) => (ToByte(color.R), ToByte(color.G), ToByte(color.B));

    static byte ToByte(float value) => (byte)MathF.Round(value * 255f);
}
