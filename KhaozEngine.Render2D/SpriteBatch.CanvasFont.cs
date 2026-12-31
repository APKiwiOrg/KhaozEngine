using System;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Render2D;

public sealed partial class SpriteBatch
{
    internal bool TryDrawCanvasFont(SpriteFont font, ReadOnlySpan<char> text, Vector2 position, Color color,
        float scale, Color? outlineColor = null, float thickness = 0)
    {
        if (font.CanvasSource is not { } source) return false;
        if (!float.IsFinite(scale) || scale <= 0) throw new ArgumentOutOfRangeException(nameof(scale));
        if (text.IsEmpty || color.A == 0 && (outlineColor is null || outlineColor.Value.A == 0)) return true;
        CanvasRows rows = OpenCanvas(out CanvasPassSpace space) ??
            throw new InvalidOperationException("Drawing a theme font requires an active native canvas pass.");

        CanvasFontMetrics metrics = source.Get();
        float pixels = metrics.PixelsPerUnit;
        Vector2 origin = position * space.Scale + space.Offset;
        Vector2 renderScale = space.Scale * (scale / pixels);
        float largestScale = MathF.Max(renderScale.X, renderScale.Y);
        float rasterScale = MathF.Max(1, largestScale);
        if (metrics.Format.Size * rasterScale > CanvasTextFormat.EmLimit)
            throw new ArgumentOutOfRangeException(nameof(scale), "The scaled em exceeds the native text limit.");

        CanvasTextOutline outline = outlineColor is { } supplied
            ? new(MathF.Max(0, thickness) * pixels / scale, supplied)
            : metrics.Outline with { Color = WithInkAlpha(metrics.Outline.Color, color) };
        CanvasTextShadows shadows = new(
            TintShadow(metrics.Shadows.First, color), TintShadow(metrics.Shadows.Second, color));
        bool mapped = renderScale != Vector2.One;
        if (mapped) rows.BeginTransform(Matrix3x2.CreateScale(renderScale) * Matrix3x2.CreateTranslation(origin));
        rows.Text(metrics.Face, text, mapped ? Vector2.Zero : origin, metrics.Format.Native(), color, outline, shadows,
            _blend == BlendMode.Additive ? CanvasRows.Additive : 0);
        if (mapped) rows.EndTransform();
        return true;
    }

    private static CanvasTextShadow TintShadow(CanvasTextShadow shadow, Color ink) =>
        shadow with { Color = WithInkAlpha(shadow.Color, ink) };

    private static Vector4 WithInkAlpha(Vector4 color, Color ink) =>
        color with { W = color.W * ink.A };
}
