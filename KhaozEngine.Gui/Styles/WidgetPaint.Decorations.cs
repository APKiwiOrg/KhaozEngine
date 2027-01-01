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

    internal WidgetBox Border(in WidgetBox box, Vector4? color, float width = 1)
    {
        if (color is not { } tint) return box;
        var line = new ThemeBorder(width / PassUnits.X, (Color)tint, BorderSides.All, 0);
        return box with { Draw = box.Draw with { Border = line } };
    }

    internal bool AtlasIcon(IconAtlas? atlas, Rect bounds, string id, Vector4 tint)
    {
        if (atlas is null || !atlas.TryGet(id, out var texture, out var uv)) return false;
        Image(bounds, texture, uv, tint);
        return true;
    }

    internal float Height(float units) => units * PassUnits.Y;

    internal void Arrow(Rect bounds, bool up, Vector4 ink)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || ink.W <= 0) return;
        float left = bounds.X + bounds.Width / 6, right = bounds.Right - bounds.Width / 6;
        float top = bounds.Y + bounds.Height / 3, bottom = bounds.Y + bounds.Height * 17 / 24;
        float edge = up ? bottom : top;
        Triangle(Pixels(new Vector2(left, edge)), Pixels(new Vector2(right, edge)),
            Pixels(new Vector2((left + right) / 2, up ? top : bottom)), ink);
    }

    internal void CloseIcon(Rect bounds, Vector4 ink)
    {
        if (!(bounds.Width > 0 && bounds.Height > 0) || ink.W <= 0) return;
        ReadOnlySpan<Vector2> outline =
        [
            new(5.6f, 4), new(12, 10.4f), new(18.4f, 4), new(20, 5.6f), new(13.6f, 12), new(20, 18.4f),
            new(18.4f, 20), new(12, 13.6f), new(5.6f, 20), new(4, 18.4f), new(10.4f, 12), new(4, 5.6f),
        ];
        Vector2 centre = Pixels(new Vector2(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2));
        Vector2 size = new Vector2(bounds.Width, bounds.Height) * _frame.Space.Scale / 24;
        for (int i = 0; i < outline.Length; i++)
        {
            Vector2 a = centre + (outline[i] - new Vector2(12)) * size;
            Vector2 b = centre + (outline[(i + 1) % outline.Length] - new Vector2(12)) * size;
            Triangle(centre, a, b, ink);
        }
    }

    private Vector4 Pixels(Rect bounds) => _frame.Units(bounds) * _frame.Assets.DrawingFactor;

    private Vector2 Pixels(Vector2 position) => position * _frame.Space.Scale + _frame.Space.Offset;

    private void Triangle(Vector2 a, Vector2 b, Vector2 c, Vector4 ink) =>
        _frame.Paint.Rows.Triangle(new(a, default, ink), new(b, default, ink), new(c, default, ink));
}
