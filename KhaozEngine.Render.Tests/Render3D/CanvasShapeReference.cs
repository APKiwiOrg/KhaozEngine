using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D.Internal;
using static KhaozEngine.Native.Interop.khaoz_canvas_fill_kind;
using static KhaozEngine.Native.Interop.khaoz_canvas_flags;

namespace KhaozEngine.Tests.Render3D;

internal static partial class CanvasShapeReference
{
    static readonly Vector4 Red = new(1, 0, 0, 1);
    static readonly Vector4 Green = new(0, 1, 0, 1);
    static readonly Vector4 Blue = new(0, 0, 1, 1);

    internal static Func<int, int, Vector4> Build(string shape, CanvasRows rows, IGpuTexture texture) => shape switch
    {
        "corners" => Corners(rows),
        "rounded-fractional-edges" => RoundedFractionalEdges(rows),
        "samplers" => Samplers(rows, texture),
        "frames" => Frames(rows, texture),
        "arc" => Arc(rows),
        "triangle" => Triangle(rows, texture),
        "fills" => Fills(rows, texture),
        "fill-modes" => FillModes(rows, texture),
        "picture-corners" => PictureCorners(rows, texture),
        "clips" => Clips(rows),
        "unsnapped-clip-edges" => UnsnappedClipEdges(rows),
        "transforms" => Transforms(rows),
        "snapping" => Snapping(rows),
        "snapped-shadow-clip" => SnappedShadowAndClip(rows),
        "arc-modes" => ArcModes(rows),
        "layers" => Layered(rows),
        "mask" => MaskedLayer(rows, texture),
        "inline-layer" => InlineLayer(rows),
        "shadow-outer" or "shadow-inset" or "shadow-cutout" or "shadow-solid" => Shadow(rows, shape),
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    static Func<int, int, Vector4> Corners(CanvasRows rows)
    {
        var bounds = new Vector4(1, 1, 10, 8);
        var radii = new Vector4(0, 2, 4, 1);
        const float border = 2.5f;
        rows.Box(bounds, Red, radii, border, Blue);
        var interior = bounds + new Vector4(border, border, -2 * border, -2 * border);
        var innerCorners = Vector4.Max(Vector4.Zero, radii - new Vector4(border));
        return (x, y) => Integrate(x, y, point =>
            InRounded(interior, innerCorners, point) ? Red : InRounded(bounds, radii, point) ? Blue : Vector4.Zero);
    }

    static Func<int, int, Vector4> RoundedFractionalEdges(CanvasRows rows)
    {
        var bounds = new Vector4(2.0625f, 1.1875f, 9.125f, 8.25f);
        var radii = new Vector4(3, 0, 0, 0);
        rows.Box(bounds, Blue, radii);
        return (x, y) => Integrate(x, y, p => InRounded(bounds, radii, p) ? Blue : Vector4.Zero);
    }

    static Func<int, int, Vector4> Samplers(CanvasRows rows, IGpuTexture texture)
    {
        var left = new Vector4(1, 1, 5, 7);
        var right = new Vector4(8, 1, 5, 7);
        var source = new Vector4(0.15f, 0.05f, 0.65f, 0.8f);
        var tint = new Vector4(0.9f, 0.55f, 0.8f, 0.65f);
        rows.Picture(left, source, tint, rows.Tables.Picture(texture, linear: false));
        rows.Picture(right, source, tint, rows.Tables.Picture(texture, linear: true));
        return (x, y) =>
        {
            Vector2 p = new(x + 0.5f, y + 0.5f);
            bool linear = InRect(right, p);
            var bound = linear ? right : left;
            if (!linear && !InRect(left, p)) return Vector4.Zero;
            p = (p - new Vector2(bound.X, bound.Y)) / new Vector2(bound.Z, bound.W);
            var uv = new Vector2(source.X, source.Y) + p * new Vector2(source.Z, source.W);
            return Premultiply(Texel(uv, linear) * tint);
        };
    }

    static Func<int, int, Vector4> Frames(CanvasRows rows, IGpuTexture texture)
    {
        var left = new Vector4(1, 1, 5, 9);
        var right = new Vector4(8, 1, 5, 9);
        var source = new Vector4(0.25f);
        var destination = new Vector4(1, 2, 1.15f, 1);
        var tile = new Vector2(1.7f, 2.3f);
        uint picture = rows.Tables.Picture(texture, linear: false);
        var uv = new Vector4(0, 0, 1, 1);
        rows.Frame(left, uv, Vector4.One, picture, source, destination, tile, (uint)KHAOZ_CANVAS_REPEAT_EDGES);
        rows.Frame(right, uv, Vector4.One, picture, source, destination, tile,
            (uint)KHAOZ_CANVAS_REPEAT_CENTER);
        return (x, y) =>
        {
            Vector2 p = new(x + 0.5f, y + 0.5f);
            bool repeat = InRect(right, p);
            var rect = repeat ? right : left;
            if (!repeat && !InRect(left, p)) return Vector4.Zero;
            var point = p - new Vector2(rect.X, rect.Y);
            bool edgeX = point.Y < destination.Y || point.Y >= rect.W - destination.W;
            bool edgeY = point.X < destination.X || point.X >= rect.Z - destination.Z;
            return Premultiply(Texel(new Vector2(
                Slice(point.X, rect.Z, destination.X, destination.Z, repeat != edgeX ? tile.X : 0),
                Slice(point.Y, rect.W, destination.Y, destination.W, repeat != edgeY ? tile.Y : 0)), false));
        };
    }

    static float Slice(float p, float extent, float first, float last, float repeat)
    {
        if (p < first) return 0.25f * p / first;
        if (p > extent - last) return 0.75f + 0.25f * (p - extent + last) / last;
        float remainder = p - first;
        return 0.25f + 0.5f * (repeat > 0 ? remainder % repeat / repeat : remainder / (extent - first - last));
    }

    static Func<int, int, Vector4> Arc(CanvasRows rows)
    {
        Vector2 center = new(7, 6);
        Vector4 shape = new(2, 4.25f, 0.37f, -4.5f);
        rows.Arc(center, shape, Green);
        return (x, y) => Integrate(x, y, point =>
        {
            Vector2 relative = point - center;
            float angle = shape.Z - MathF.Atan2(relative.Y, relative.X);
            if (angle < 0) angle += 2 * MathF.PI;
            float radius = relative.Length();
            return angle <= -shape.W && radius >= shape.X && radius <= shape.Y ? Green : Vector4.Zero;
        });
    }

    static Func<int, int, Vector4> Triangle(CanvasRows rows, IGpuTexture texture)
    {
        var a = new CanvasVertex(new(1.125f, 2.125f), new(0.1f, 0.2f), Red);
        var b = new CanvasVertex(new(12, 3), new(0.8f, 0.1f), Green);
        var c = new CanvasVertex(new(4, 10), new(0.2f, 0.9f), Blue);
        rows.Triangle(a, b, c, rows.Tables.Picture(texture, linear: true));
        Vector2 ab = b.Position - a.Position;
        Vector2 ac = c.Position - a.Position;
        return (x, y) =>
        {
            var p = new Vector2(x + 0.5f, y + 0.5f) - a.Position;
            float det = Cross(ab, ac);
            float u = Cross(p, ac) / det;
            float v = Cross(ab, p) / det;
            float w = 1 - u - v;
            if (u < 0 || v < 0 || w < 0) return Vector4.Zero;
            return Premultiply(Texel(w * a.Uv + u * b.Uv + v * c.Uv, true) * (w * a.Color + u * b.Color + v * c.Color));
        };
    }

    static Func<int, int, Vector4> Fills(CanvasRows rows, IGpuTexture texture)
    {
        var left = new Vector4(1, 1, 5, 8);
        var right = new Vector4(8, 1, 5, 8);
        var radial = new CanvasGradientStop[8];
        for (int i = 0; i < radial.Length; i++)
            radial[i] = new(i / 7f, new Vector4(i / 7f, (i % 3) / 2f, (7 - i) / 7f, 0.9f));

        Vector2 origin = new(1, 1);
        Vector2 axis = new(4, 7);
        Vector2 center = new(10, 4);
        Vector2 radius = new(4, 5);
        uint picture = rows.Tables.Picture(texture, linear: false);
        uint linear = rows.Tables.Fill(KHAOZ_CANVAS_FILL_LINEAR, new Vector4(origin.X, origin.Y, axis.X, axis.Y),
            [new(0, Red), new(1, Blue)]);
        uint round = rows.Tables.Fill(KHAOZ_CANVAS_FILL_RADIAL, new Vector4(center.X, center.Y, radius.X, radius.Y),
            radial, picture, new Vector4(8, 1, 1.7f, 1.9f));
        rows.Box(left, Vector4.One, fill: linear);
        rows.Box(right, Vector4.One, fill: round);

        return (x, y) =>
        {
            Vector2 p = new(x + 0.5f, y + 0.5f);
            if (InRect(left, p))
                return Vector4.Lerp(Red, Blue, Math.Clamp(Vector2.Dot(p - origin, axis) / axis.LengthSquared(), 0, 1));
            if (!InRect(right, p))
                return Vector4.Zero;
            float t = Math.Clamp(((p - center) / radius).Length(), 0, 1) * 7;
            int low = Math.Min((int)t, 6);
            var uv = (p - new Vector2(8, 1)) / new Vector2(1.7f, 1.9f);
            uv -= new Vector2(MathF.Floor(uv.X), MathF.Floor(uv.Y));
            return Premultiply(Vector4.Lerp(radial[low].Color, radial[low + 1].Color, t - low) * Texel(uv, false));
        };
    }

    static Func<int, int, Vector4> FillModes(CanvasRows rows, IGpuTexture texture)
    {
        var left = new Vector4(1, 1, 5, 8);
        var right = new Vector4(8, 1, 5, 8);
        var tile = new Vector4(0.15f, 0.35f, 2.3f, 1.9f);
        uint picture = rows.Tables.Picture(texture, linear: false);
        uint solid = rows.Tables.Fill(KHAOZ_CANVAS_FILL_SOLID, default, [new(0, Red)], picture, tile);
        uint linear = rows.Tables.Fill(KHAOZ_CANVAS_FILL_LINEAR, new Vector4(8, 1, 5, 0),
            [new(0, Green), new(1, Blue)], picture, tile);
        rows.Box(left, Vector4.One, fill: solid);
        rows.Box(right, Vector4.One, fill: linear);
        return (x, y) =>
        {
            var p = new Vector2(x + 0.5f, y + 0.5f);
            bool gradient = InRect(right, p);
            if (!gradient && !InRect(left, p)) return Vector4.Zero;
            var uv = (p - new Vector2(tile.X, tile.Y)) / new Vector2(tile.Z, tile.W);
            uv -= new Vector2(MathF.Floor(uv.X), MathF.Floor(uv.Y));
            var color = gradient ? Vector4.Lerp(Green, Blue, (p.X - 8) / 5) : Red;
            return Premultiply(color * Texel(uv, false));
        };
    }

    static Func<int, int, Vector4> PictureCorners(CanvasRows rows, IGpuTexture texture)
    {
        var bounds = new Vector4(2, 2, 8, 8);
        var radii = new Vector4(4, 0, 2, 1);
        uint picture = rows.Tables.Picture(texture, linear: true);
        rows.Picture(bounds, new Vector4(0, 0, 1, 1), Vector4.One, picture, radii);
        return (x, y) =>
        {
            Vector2 uv = (new Vector2(x + 0.5f, y + 0.5f) - new Vector2(2)) / 8;
            Vector4 color = Premultiply(Texel(uv, true));
            return Integrate(x, y, point => InRounded(bounds, radii, point) ? color : Vector4.Zero);
        };
    }

    static Vector4 Integrate(int x, int y, Func<Vector2, Vector4> at)
    {
        Vector4 result = default;
        for (int j = 0; j < 16; j++)
        for (int i = 0; i < 16; i++)
            result += at(new Vector2(x + (i + 0.5f) / 16, y + (j + 0.5f) / 16));
        return result / 256;
    }

    static bool InRect(Vector4 b, Vector2 p) => p.X >= b.X && p.Y >= b.Y && p.X < b.X + b.Z && p.Y < b.Y + b.W;

    static bool InRounded(Vector4 b, Vector4 r, Vector2 p)
    {
        if (!InRect(b, p)) return false;
        Vector2 q = p - new Vector2(b.X, b.Y);
        if (q.X < r.X && q.Y < r.X) return Vector2.DistanceSquared(q, new Vector2(r.X)) <= r.X * r.X;
        if (q.X > b.Z - r.Y && q.Y < r.Y) return Vector2.DistanceSquared(q, new Vector2(b.Z - r.Y, r.Y)) <= r.Y * r.Y;
        if (q.X > b.Z - r.Z && q.Y > b.W - r.Z) return Vector2.DistanceSquared(q, new Vector2(b.Z - r.Z, b.W - r.Z)) <= r.Z * r.Z;
        if (q.X < r.W && q.Y > b.W - r.W) return Vector2.DistanceSquared(q, new Vector2(r.W, b.W - r.W)) <= r.W * r.W;
        return true;
    }

    static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    static Vector4 Premultiply(Vector4 c) => new(c.X * c.W, c.Y * c.W, c.Z * c.W, c.W);

    static Vector4 Texel(Vector2 uv, bool linear)
    {
        Vector2 p = uv * 4;
        if (!linear) return Pixel((int)p.X, (int)p.Y);
        p -= new Vector2(0.5f);
        int x = (int)MathF.Floor(p.X);
        int y = (int)MathF.Floor(p.Y);
        return Vector4.Lerp(Vector4.Lerp(Pixel(x, y), Pixel(x + 1, y), p.X - x),
            Vector4.Lerp(Pixel(x, y + 1), Pixel(x + 1, y + 1), p.X - x), p.Y - y);
    }

    static Vector4 Pixel(int x, int y)
    {
        x = Math.Clamp(x, 0, 3);
        y = Math.Clamp(y, 0, 3);
        return new Vector4(40 + 60 * x, 30 + 65 * y, 60 + 25 * (x + y), 255 - 10 * (x + y)) / 255;
    }

    internal static byte[] Texels()
    {
        var rgba = new byte[4 * 4 * 4];
        for (int y = 0; y < 4; y++)
        for (int x = 0; x < 4; x++)
        {
            Vector4 pixel = Pixel(x, y) * 255;
            int i = (y * 4 + x) * 4;
            rgba[i] = (byte)MathF.Round(pixel.X);
            rgba[i + 1] = (byte)MathF.Round(pixel.Y);
            rgba[i + 2] = (byte)MathF.Round(pixel.Z);
            rgba[i + 3] = (byte)MathF.Round(pixel.W);
        }
        return rgba;
    }

    internal static float MaxChannel(this Vector4 v) => MathF.Max(MathF.Max(v.X, v.Y), MathF.Max(v.Z, v.W));
}
