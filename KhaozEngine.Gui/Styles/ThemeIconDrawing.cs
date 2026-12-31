using System;
using System.Numerics;
using System.Text;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal sealed class ThemeIconDrawing(CanvasRows rows)
{
    private static readonly Vector3 Luminance = new(0.2126f, 0.7152f, 0.0722f);

    internal void Icon(ThemeAssets assets, in ThemeBox box, IconNumber icon, Vector2 topLeft, float size, Vector4? tint = null, Vector4? color = null)
    {
        int letter = assets.Styles.Letter(icon);
        if (letter == Theme.NoLetter || size <= 0) return;

        float share = box.Blend.Share;
        ref readonly StyleLook from = ref assets.Styles.Look(box.Style, box.Blend.From);
        ref readonly StyleLook to = ref assets.Styles.Look(box.Style, box.Blend.To);
        Vector4 ink = ThemeBoxPaint.WithAlpha((color ?? Paint(from, to, share)) * (tint ?? Vector4.One), box.Opacity);
        if (ink.W <= 0) return;

        float scale = assets.DrawingFactor;
        float em = ThemeTextFormat.Em(size, scale);
        Vector2 centre = assets.IconCentre(letter);
        float x = ThemeTextFormat.Pixels((double)topLeft.X + box.Move.X + size * 0.5, scale) - centre.X * em;
        float baseline = ThemeTextFormat.Pixels((double)topLeft.Y + box.Move.Y + size * 0.5, scale) - centre.Y * em;
        var place = new Vector2(
            ThemeTextFormat.Pixels(ThemePixels.Round((double)x * 4) * 0.25, 1),
            ThemeTextFormat.Pixels(ThemePixels.Round(baseline) - assets.IconAscent * em, 1));

        Span<char> units = stackalloc char[2];
        int length = new Rune(letter).EncodeToUtf16(units);
        rows.Icon(assets.Font(assets.Styles.Theme.IconFont), units[..length], place, em, ink);
    }

    private static Vector4 Paint(in StyleLook from, in StyleLook to, float share)
    {
        Vector4 tint = ThemeBoxPaint.Tint(from.Content.Tint, to.Content.Tint, share);
        Vector4 ink = ThemeInk.Blend(from.Ink, to.Ink, share) * tint;
        var rgb = new Vector3(ink.X, ink.Y, ink.Z);
        float grey = ThemeBoxPaint.Lerp(from.Content.Grey, to.Content.Grey, share);
        float gain = 1 + ThemeBoxPaint.Lerp(from.Content.Bright, to.Content.Bright, share);
        Vector3 color = Vector3.Min(Vector3.Lerp(rgb, new(Vector3.Dot(rgb, Luminance)), grey) * gain, Vector3.One);
        return new(color, ink.W * ThemeBoxPaint.Lerp(from.Content.Opacity, to.Content.Opacity, share));
    }
}
