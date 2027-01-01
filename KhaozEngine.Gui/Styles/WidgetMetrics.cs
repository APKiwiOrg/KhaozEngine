using System.Numerics;
using KhaozEngine.Render2D;
using KhaozEngine.Primitives;

namespace KhaozEngine.Gui.Styles;

internal readonly record struct WidgetMetrics(Vector4 Pad, Vector2 Minimum, float Gap, bool HasPad)
{
    internal static bool TryGet(SpriteFont? font, SpriteBatch? batch, string style, out WidgetMetrics metrics)
    {
        ThemePass pass = font?.CanvasSource is ThemeFontSource source ? source.Pass : ThemePass.Default;
        return TryGet(WidgetPaint.FindTheme(font, batch), style, out metrics, pass);
    }

    internal static bool TryGet(WindowTheme? theme, string style, out WidgetMetrics metrics, ThemePass pass = ThemePass.Default)
    {
        metrics = default;
        if (theme is not { Started: true }) return false;
        metrics = Read(theme.Assets.Styles, style, new(theme.Factor / theme.PassScales.PixelsPerUnit(pass)));
        return true;
    }

    internal static WidgetMetrics Read(ThemeStyles styles, string style, Vector2 units, StyleState state = StyleState.Rest)
    {
        ref readonly StyleLook look = ref styles.Look(styles.Style(style), state);
        return new(new(look.Pad.Left * units.X, look.Pad.Top * units.Y, look.Pad.Right * units.X, look.Pad.Bottom * units.Y),
            look.Min * units, look.Gap * units.X, look.HasPad);
    }

    internal static bool LabelFits(float desired, float available) => desired - available <= 1f / 64;

    internal static Rect FitSides(Rect outer, Rect content, float desired, float minimum)
    {
        float extra = System.MathF.Max(0, desired - content.Width);
        float left = System.MathF.Max(0, content.X - outer.X - minimum);
        float right = System.MathF.Max(0, outer.Right - content.Right - minimum);
        float takeLeft = System.Math.Clamp(extra / 2, System.MathF.Min(left, System.MathF.Max(0, extra - right)), left);
        float takeRight = System.MathF.Min(right, extra - takeLeft);
        return content with { X = content.X - takeLeft, Width = content.Width + takeLeft + takeRight };
    }

    internal float Horizontal => Pad.X + Pad.Z;
    internal float Vertical => Pad.Y + Pad.W;

    internal Rect Content(Rect bounds) => new(bounds.X + Pad.X, bounds.Y + Pad.Y,
        System.MathF.Max(0, bounds.Width - Horizontal), System.MathF.Max(0, bounds.Height - Vertical));

}
