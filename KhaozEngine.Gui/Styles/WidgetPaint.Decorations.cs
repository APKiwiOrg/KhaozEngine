using System;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal readonly partial struct WidgetPaint
{
    internal void Image(Rect bounds, Texture2D texture, Vector4 uv, Vector4 tint)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || tint.W <= 0) return;
        CanvasRows rows = _frame.Paint.Rows;
        uint picture = rows.Tables.Picture(texture.Handle, linear: true);
        rows.Picture(Pixels(bounds), uv, tint, picture);
    }

    internal void Solid(Rect bounds, Vector4 ink)
    {
        if (bounds.Width > 0 && bounds.Height > 0 && ink.W > 0)
            _frame.Paint.Rows.Box(Pixels(bounds), ink, flags: CanvasRows.Snap);
    }

    internal WidgetBox IconBox(string style) => new(
        new(default, default, default, _frame.Assets.Styles.Style(style), ThemeBlend.At(StyleState.Rest), false, false), default);

    internal void Cooldown(Rect bounds, float fraction, Vector4? tint, string name = "slot.cooldown", float opacity = 1)
    {
        var style = _frame.Assets.Styles.Style(name);
        Vector4 color = ThemeBoxPaint.WithAlpha(tint ?? _frame.Assets.Styles.Look(style, StyleState.Rest).Fill.Color, opacity);
        Span<GuiDraw.CooldownQuad> quads = stackalloc GuiDraw.CooldownQuad[GuiDraw.MaxCooldownQuads];
        int count = GuiDraw.CooldownSweepQuads(bounds, fraction, quads);
        for (int i = 0; i < count; i++)
        {
            GuiDraw.CooldownQuad quad = quads[i];
            Vector2 a = Pixels(quad.P0), b = Pixels(quad.P1), c = Pixels(quad.P2), d = Pixels(quad.P3);
            Triangle(a, b, c, color);
            if (c != d) Triangle(a, c, d, color);
        }
    }

    internal void Cross(Rect bounds, float inset, Vector4 ink)
    {
        Vector2 topLeft = new(bounds.X + inset, bounds.Y + inset);
        Vector2 bottomRight = new(bounds.Right - inset, bounds.Bottom - inset);
        if (topLeft.X >= bottomRight.X || topLeft.Y >= bottomRight.Y) return;
        Stroke(topLeft, bottomRight, ink);
        Stroke(new(bottomRight.X, topLeft.Y), new(topLeft.X, bottomRight.Y), ink);
    }

    internal void Chevron(Rect bounds, bool up, Vector4 ink)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || ink.W <= 0) return;
        Vector2 centre = new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        float halfWidth = bounds.Width / 3, halfHeight = bounds.Height / 6;
        float rise = up ? -halfHeight : halfHeight;
        Vector2 left = centre + new Vector2(-halfWidth, -rise);
        Vector2 tip = centre + new Vector2(0, rise);
        Vector2 right = centre + new Vector2(halfWidth, -rise);
        Stroke(left, tip, ink);
        Stroke(tip, right, ink);
    }

    private Vector4 Pixels(Rect bounds) => _frame.Units(bounds) * _frame.Assets.DrawingFactor;

    private Vector2 Pixels(Vector2 position) => position * _frame.Space.Scale + _frame.Space.Offset;

    private void Stroke(Vector2 start, Vector2 end, Vector4 ink)
    {
        start = Pixels(start);
        end = Pixels(end);
        Vector2 delta = end - start;
        Vector2 side = Vector2.Normalize(new(-delta.Y, delta.X)) * 0.75f;
        Triangle(start + side, start - side, end - side, ink);
        Triangle(start + side, end - side, end + side, ink);
    }

    private void Triangle(Vector2 a, Vector2 b, Vector2 c, Vector4 ink) =>
        _frame.Paint.Rows.Triangle(new(a, default, ink), new(b, default, ink), new(c, default, ink));
}
