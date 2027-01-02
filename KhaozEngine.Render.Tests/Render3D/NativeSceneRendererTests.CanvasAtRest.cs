using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeFact]
    public void VulkanCanvasLayerAtRestIsOnePictureUnderItsMotion()
    {
        using var device = new CppVulkanProvider().CreateHeadless().Device;
        CanvasLayerAtRestIsOnePictureUnderItsMotion(device);
    }

    [MetalCandidateFact]
    public void MetalCanvasLayerAtRestIsOnePictureUnderItsMotion()
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        CanvasLayerAtRestIsOnePictureUnderItsMotion(device);
    }

    static void CanvasLayerAtRestIsOnePictureUnderItsMotion(IGpuDevice device)
    {
        const int width = 180, height = 130;
        using var font = new NativeFont(DefaultFont.Bytes);
        var parent = Matrix3x2.CreateScale(1.25f) * Matrix3x2.CreateTranslation(3, 2.5f);
        var bounds = new Vector4(10, 8, 100, 72);
        var center = new Vector2(60, 44);

        foreach (float opacity in (float[])[1, 0.5f])
        foreach (Vector2 move in (Vector2[])[Vector2.Zero, new(4, -2), new(0.4f, 0), new(0.4f, 0.4f)])
        {
            var motion = Matrix3x2.CreateTranslation(move);
            Assert.Equal(Render(motion, opacity, false), Render(motion, opacity, true));
        }

        byte[] rest = Render(Matrix3x2.Identity, 1, false);
        foreach (Matrix3x2 motion in (Matrix3x2[])[Matrix3x2.CreateScale(0.96f, center), Matrix3x2.CreateScale(1.2f, 0.9f, center),
            Matrix3x2.CreateRotation(0.2f, center) * Matrix3x2.CreateTranslation(1.3f, 0.4f)])
        {
            Assert.True(Matrix3x2.Invert(parent, out Matrix3x2 back));
            Assert.True(Matrix3x2.Invert(back * motion * parent, out Matrix3x2 source));
            byte[] actual = Render(motion, 0.5f, true);
            float worst = 0;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                Vector2 from = Vector2.Transform(new Vector2(x + 0.5f, y + 0.5f), source) - new Vector2(0.5f);
                for (int channel = 0; channel < 4; channel++)
                    worst = MathF.Max(worst, MathF.Abs(Between(rest, from, channel) * 0.5f - actual[(y * width + x) * 4 + channel]));
            }
            Assert.True(worst <= 3, $"The picture differs by {worst} under {motion}.");
        }

        byte[] Render(Matrix3x2 motion, float opacity, bool atRest)
        {
            using var rows = new CanvasRows();
            rows.BeginTransform(parent);
            rows.BeginLayer(bounds, opacity, motion, atRest: atRest);
            rows.Box(new Vector4(14, 12, 92, 64), new Vector4(0.1f, 0.3f, 0.5f, 1), new Vector4(7));
            rows.Text(font, "Rest 27", new Vector2(18, 20), new khaoz_text_style { size = 22 }, Vector4.One);
            rows.EndLayer();
            rows.EndTransform();
            return RenderCanvasText(device, width, height, rows);
        }

        static float Between(byte[] picture, Vector2 at, int channel)
        {
            int x = (int)MathF.Floor(at.X), y = (int)MathF.Floor(at.Y);
            float right = at.X - x, down = at.Y - y;
            return float.Lerp(float.Lerp(At(x, y), At(x + 1, y), right), float.Lerp(At(x, y + 1), At(x + 1, y + 1), right), down);

            float At(int column, int row) =>
                column < 0 || row < 0 || column >= width || row >= height ? 0 : picture[(row * width + column) * 4 + channel];
        }
    }
}
