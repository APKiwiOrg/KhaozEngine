using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Tests.Render3D;

internal static partial class CanvasShapeReference
{
    static Func<int, int, Vector4> Layered(CanvasRows rows)
    {
        var green = new Vector4(1, 1, 3, 2);
        var red = new Vector4(3, 3, 6, 5);
        var blue = new Vector4(5, 4, 6, 4);
        rows.BeginLayer(new Vector4(1, 1, 12, 10), 0.5f);
        rows.Box(green, Green);
        rows.BeginLayer(new Vector4(3, 3, 8, 6), 0.5f);
        rows.Box(red, Red);
        rows.Box(blue, Blue);
        rows.EndLayer();
        rows.EndLayer();

        return (x, y) =>
        {
            var point = new Vector2(x + 0.5f, y + 0.5f);
            if (InRect(green, point)) return Green * 0.5f;
            if (InRect(blue, point)) return Blue * 0.25f;
            if (InRect(red, point)) return Red * 0.25f;
            return Vector4.Zero;
        };
    }

    static Func<int, int, Vector4> MaskedLayer(CanvasRows rows, IGpuTexture texture)
    {
        var bounds = new Vector4(2, 2, 8, 6);
        var rotation = Matrix3x2.CreateRotation(MathF.PI / 2, new Vector2(6, 5));
        var motion = rotation * Matrix3x2.CreateTranslation(1, 1);
        var color = new Vector4(0.85f, 0.55f, 0.25f, 1);
        rows.BeginLayer(bounds, 0.65f, motion, rows.Tables.Picture(texture, linear: true));
        rows.Box(bounds, color);
        rows.EndLayer();

        Matrix3x2.Invert(motion, out var inverse);
        return (x, y) =>
        {
            var point = Vector2.Transform(new Vector2(x + 0.5f, y + 0.5f), inverse);
            if (!InRect(bounds, point)) return Vector4.Zero;
            Vector2 uv = (point - new Vector2(bounds.X, bounds.Y)) / new Vector2(bounds.Z, bounds.W);
            return color * (Texel(uv, true).W * 0.65f);
        };
    }

    static Func<int, int, Vector4> InlineLayer(CanvasRows rows)
    {
        var bounds = new Vector4(2, 2, 7, 6);
        rows.BeginLayer(bounds, 1f, Matrix3x2.CreateTranslation(2, 1));
        rows.Box(new Vector4(0, 3, 10, 2), Red);
        rows.EndLayer();

        return (x, y) => InRect(new Vector4(4, 4, 7, 2), new Vector2(x + 0.5f, y + 0.5f)) ? Red : Vector4.Zero;
    }
}
