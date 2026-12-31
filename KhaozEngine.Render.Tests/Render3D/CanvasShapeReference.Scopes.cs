using System;
using System.Numerics;
using KhaozEngine.Render2D.Internal;
using static KhaozEngine.Native.Interop.khaoz_canvas_flags;

namespace KhaozEngine.Tests.Render3D;

internal static partial class CanvasShapeReference
{
    static Func<int, int, Vector4> Clips(CanvasRows rows)
    {
        Vector4 outer = new(1, 1, 11, 9);
        Vector4 outerRadii = new(0, 4, 2, 1);
        Vector4 inner = new(2.25f, 0, 8.5f, 8);
        Vector4 innerRadii = new(3, 1, 0, 2);
        rows.BeginClip(outer, outerRadii);
        rows.BeginClip(inner, innerRadii);
        rows.Box(new Vector4(0, 0, 14, 12), Blue);
        rows.EndClip();
        rows.Box(new Vector4(0, 8, 14, 4), Green);
        rows.EndClip();
        return (x, y) => Integrate(x, y, point =>
        {
            if (!InRounded(outer, outerRadii, point)) return Vector4.Zero;
            if (point.Y >= 8) return Green;
            return InRounded(inner, innerRadii, point) ? Blue : Vector4.Zero;
        });
    }

    static Func<int, int, Vector4> Transforms(CanvasRows rows)
    {
        var parent = Matrix3x2.CreateScale(1.25f, 1.5f) * Matrix3x2.CreateTranslation(2.5f, 1);
        var child = Matrix3x2.CreateRotation(0.45f, new Vector2(2, 2)) * Matrix3x2.CreateTranslation(1, 2);
        var bounds = new Vector4(0.5f, 0.5f, 5, 3);
        var radii = new Vector4(0, 0.5f, 1.5f, 0.25f);
        rows.BeginTransform(parent);
        rows.BeginTransform(child);
        rows.Box(bounds, Red, radii);
        rows.EndTransform();
        rows.EndTransform();
        Matrix3x2.Invert(child * parent, out var inverse);
        return (x, y) => Integrate(x, y, point =>
            InRounded(bounds, radii, Vector2.Transform(point, inverse)) ? Red : Vector4.Zero);
    }

    static Func<int, int, Vector4> Snapping(CanvasRows rows)
    {
        float[] scales = [1, 1.25f, 1.5f, 2];
        var boxes = new Vector4[scales.Length];
        var lines = new Vector4[scales.Length];
        for (int i = 0; i < scales.Length; i++)
        {
            float scale = scales[i];
            var offset = new Vector2(0.45f + 3.2f * i, 1.4f + i);
            rows.BeginTransform(Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(offset));
            rows.Box(new Vector4(0, 0, 1.5f, 2.5f), Vector4.Zero, Vector4.Zero, 1, Blue, (uint)KHAOZ_CANVAS_SNAP);
            rows.EndTransform();
            var a = new Vector2(MathF.Round(offset.X), MathF.Round(offset.Y));
            var b = new Vector2(MathF.Round(offset.X + 1.5f * scale), MathF.Round(offset.Y + 2.5f * scale));
            boxes[i] = new Vector4(a.X, a.Y, b.X - a.X, b.Y - a.Y);
            rows.BeginTransform(Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(offset.X, 9.1f));
            rows.Box(new Vector4(0, 0, 1.4f, CanvasRows.HairlineWidth), Blue, flags: (uint)KHAOZ_CANVAS_SNAP);
            rows.EndTransform();
            lines[i] = new Vector4(a.X, 9, MathF.Round(offset.X + 1.4f * scale) - a.X, 1);
        }
        return (x, y) =>
        {
            var p = new Vector2(x + 0.5f, y + 0.5f);
            for (int i = 0; i < boxes.Length; i++)
            {
                var box = boxes[i];
                float width = Math.Max(1, MathF.Round(scales[i]));
                if (InRect(box, p) && !InRect(box + new Vector4(width, width, -2 * width, -2 * width), p))
                    return Blue;
            }
            foreach (var line in lines)
                if (InRect(line, p))
                    return Blue;
            return Vector4.Zero;
        };
    }

    static Func<int, int, Vector4> SnappedShadowAndClip(CanvasRows rows)
    {
        const uint snap = (uint)KHAOZ_CANVAS_SNAP;
        const uint knockout = (uint)KHAOZ_CANVAS_SHADOW_KNOCKOUT;
        var bounds = new Vector4(2.2f, 2, 6.8f, 4);
        rows.BeginTransform(Matrix3x2.CreateScale(1.25f) * Matrix3x2.CreateTranslation(0.45f, 0.45f));
        rows.Shadow(bounds, Vector4.Zero, Red, Vector2.Zero, 1.6f, 0, snap | knockout);
        rows.BeginClip(bounds, flags: snap);
        rows.Box(bounds, Blue, flags: snap);
        rows.EndClip();
        rows.EndTransform();

        var snapped = new Vector4(3, 3, 9, 5);
        var shadow = new Vector4(1, 1, 13, 9);
        return (x, y) => Integrate(x, y, p =>
            InRect(snapped, p) ? Blue : InRounded(shadow, new Vector4(2), p) ? Red : Vector4.Zero);
    }

    static Func<int, int, Vector4> UnsnappedClipEdges(CanvasRows rows)
    {
        var bounds = new Vector4(1.0625f, 2.1875f, 8.125f, 7.25f);
        rows.BeginClip(bounds);
        rows.Box(new Vector4(0, 0, 14, 12), Blue);
        rows.EndClip();
        return (x, y) => Integrate(x, y, p => InRect(bounds, p) ? Blue : Vector4.Zero);
    }

    static Func<int, int, Vector4> ArcModes(CanvasRows rows)
    {
        const float turn = MathF.PI * 2;
        rows.Arc(new Vector2(2.5f, 6), new Vector4(0.8f, 2, 0, turn), Red);
        rows.Arc(new Vector2(7, 6), new Vector4(0, 2, 0, turn), Green);
        rows.Arc(new Vector2(11.5f, 6), new Vector4(0, 2, 0, MathF.PI * 0.5f), Blue);
        return (x, y) => Integrate(x, y, point =>
        {
            float ring = Vector2.DistanceSquared(point, new Vector2(2.5f, 6));
            if (ring is >= 0.64f and <= 4) return Red;
            if (Vector2.DistanceSquared(point, new Vector2(7, 6)) <= 4) return Green;
            Vector2 pie = point - new Vector2(11.5f, 6);
            return pie.X >= 0 && pie.Y >= 0 && pie.LengthSquared() <= 4 ? Blue : Vector4.Zero;
        });
    }
}
