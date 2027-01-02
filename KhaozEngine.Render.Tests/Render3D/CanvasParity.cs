using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_canvas_flags;

namespace KhaozEngine.Tests.Render3D;

internal static class CanvasParity
{
    const int Width = 18;
    const int Height = 16;
    static readonly Vector4 Bounds = new(3, 3, 10, 9);
    static readonly Vector4 White = Vector4.One;
    static readonly Vector4 Uv = new(0, 0, 1, 1);
    static readonly Rect Clip = new(5, 5, 4, 5);
    static readonly Color Clear = new(0, 0, 0, 0);

    internal static void Holds(IGpuDevice device, string item)
    {
        var factory = device.Factory;
        using var image = factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        using var pixel = Texture2D.Wrap(image, 1, 1, false);
        var channels = item is "box" or "rounded" or "clip"
            ? new byte[] {255, 255, 255, 255}
            : new byte[] {97, 179, 241, item is "picture" ? (byte)255 : (byte)163};
        device.UpdateTexture(image, channels, 0, 0, 1, 1);
        Vector4 tint = item is "tinted" or "additive" ? new(0.8f, 0.56f, 0.91f, 0.75f) : White;
        var color = (Color)tint;
        using var surface = new Surface(device);
        using var batch = new SpriteBatch(device, surface.Framebuffer.Outputs);
        using var canvas = new NativeCanvas(device);
        var legacy = surface.Render(commands =>
        {
            batch.NewFrame(commands, Width, Height);
            batch.Begin(SamplerMode.Point);
            if (item == "clip")
                batch.SetScissor(Clip);
            if (item == "additive")
                batch.BlendMode = BlendMode.Additive;
            if (item == "rounded")
                batch.DrawRounded(pixel, Bounds, color, cornerRadius: 3, softness: 1);
            else
                batch.Draw(pixel, Bounds, Uv, color);
            batch.End();
        });
        var actual = surface.Render(commands =>
        {
            using var rows = new CanvasRows();
            if (item == "clip")
                rows.BeginClip(new Vector4(Clip.X, Clip.Y, Clip.Width, Clip.Height));
            if (item is "box" or "rounded" or "clip")
                rows.Box(Bounds, tint, item == "rounded" ? new Vector4(3) : Vector4.Zero);
            else
                rows.Picture(Bounds, Uv, tint, rows.Tables.Picture(image, linear: false),
                    flags: item == "additive" ? (uint)KHAOZ_CANVAS_ADDITIVE : 0);
            if (item == "clip")
                rows.EndClip();
            canvas.Record(commands, surface.Framebuffer, rows);
        });

        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            int index = (y * Width + x) * 4;
            bool curvedCorner = item == "rounded" &&
                (x < Bounds.X + 3 || x >= Bounds.X + Bounds.Z - 3) &&
                (y < Bounds.Y + 3 || y >= Bounds.Y + Bounds.W - 3);
            if (curvedCorner)
            {
                for (int c = 0; c < 3; c++)
                    Assert.InRange(Math.Abs(legacy[index + c] - actual[index + c]), 0, 64);
                continue;
            }
            for (int c = 0; c < 3; c++)
                Assert.InRange(Math.Abs(legacy[index + c] - actual[index + c]), 0, 1);
            int canvasAlpha = actual[index + 3];
            int legacyAlpha = legacy[index + 3];
            if (item == "additive")
            {
                Assert.Equal(0, canvasAlpha);
                bool drawn = x >= Bounds.X && x < Bounds.X + Bounds.Z && y >= Bounds.Y && y < Bounds.Y + Bounds.W;
                float sourceAlpha = drawn ? channels[3] * tint.W / 255f : 0;
                Assert.InRange(MathF.Abs(legacyAlpha - sourceAlpha * sourceAlpha * 255), 0, 1);
            }
            else
                Assert.InRange(Math.Abs(canvasAlpha * canvasAlpha / 255f - legacyAlpha), 0, 1.5f);
        }
    }

    sealed class Surface : IDisposable
    {
        readonly IGpuDevice _device;
        readonly IGpuTexture _target;
        readonly IGpuCommandList _commands;

        internal IGpuFramebuffer Framebuffer { get; }

        internal Surface(IGpuDevice device)
        {
            _device = device;
            _target = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
                GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
            Framebuffer = device.Factory.CreateFramebuffer(null, _target);
            _commands = device.Factory.CreateCommandList();
        }

        internal byte[] Render(Action<IGpuCommandList> draw)
        {
            using (GpuRecording.Open(_device, _commands, nameof(CanvasParity)))
            {
                _commands.SetFramebuffer(Framebuffer);
                _commands.ClearColorTarget(0, Clear);
                draw(_commands);
            }
            _device.Submit(_commands);
            return GpuReadback.ToRgba(_device, _target, Width, Height);
        }

        public void Dispose()
        {
            _commands.Dispose();
            Framebuffer.Dispose();
            _target.Dispose();
        }
    }
}
