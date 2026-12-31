using System.Numerics;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui.Styles;

internal readonly record struct WidgetMetrics(Vector4 Pad, Vector2 Minimum, float Gap, bool HasPad)
{
    internal static bool TryGet(SpriteFont? font, SpriteBatch? batch, string style, out WidgetMetrics metrics)
    {
        if (WidgetPaint.FindTheme(font, batch) is not { } theme)
        {
            metrics = default;
            return false;
        }

        ThemePass pass = font?.CanvasSource is ThemeFontSource source ? source.Pass : ThemePass.Default;
        float scale = theme.Factor / theme.PassScales.PixelsPerUnit(pass);
        ThemeStyles styles = theme.Assets.Styles;
        ref readonly StyleLook look = ref styles.Look(styles.Style(style), StyleState.Rest);
        var pad = new Vector4(look.Pad.Left, look.Pad.Top, look.Pad.Right, look.Pad.Bottom);
        metrics = new(pad * scale, look.Min * scale, look.Gap * scale, look.HasPad);
        return true;
    }

    internal float PadX => System.MathF.Max(Pad.X, Pad.Z);
    internal float PadY => System.MathF.Max(Pad.Y, Pad.W);
}
