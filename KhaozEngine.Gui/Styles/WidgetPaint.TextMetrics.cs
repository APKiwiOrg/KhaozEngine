using System;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui.Styles;

internal readonly partial struct WidgetPaint
{
    internal static float WrappedLabelHeight(SpriteFont? font, SpriteBatch? batch, string style, string text, float width,
        ref WidgetPart part)
    {
        WindowTheme theme = FindTheme(font, batch)!;
        ThemePass pass = font?.CanvasSource is ThemeFontSource source ? source.Pass : ThemePass.Default;
        float units = theme.Factor / theme.PassScales.PixelsPerUnit(pass);
        ThemeStyles styles = theme.Assets.Styles;
        ThemeTextLayout layout = part.Layout;
        layout.Prepare(theme.Assets, styles.Look(styles.Style(style), StyleState.Rest).TextRow, text,
            MathF.Max(0, width) / units, int.MaxValue, wrap: true, keepSpaces: true);
        return layout.Height * units;
    }

    internal static bool UsesNativeText(ITextMeasurer font) => font is SpriteFont { CanvasSource: not null };

    internal static float CaretAdvance(ITextMeasurer font, ReadOnlySpan<char> line, int boundary)
    {
        if (boundary <= 0) return 0;
        if (boundary >= line.Length) return font.Measure(line).X;
        int units = ScalarUnits(line, boundary);
        return font.Measure(line[..(boundary + units)]).X - font.Measure(line.Slice(boundary, units)).X;
    }

    internal static int IndexAtCaret(ITextMeasurer font, ReadOnlySpan<char> line, int last, float x, float scale)
    {
        double position = 0;
        int next = 0;
        int currentUnits = line.IsEmpty ? 0 : ScalarUnits(line, 0);
        while (next < last)
        {
            int current = next;
            next = current + currentUnits;
            int nextUnits = next < line.Length ? ScalarUnits(line, next) : 0;
            float advance = nextUnits == 0 ? font.Measure(line.Slice(current, currentUnits)).X :
                font.Measure(line.Slice(current, currentUnits + nextUnits)).X - font.Measure(line.Slice(next, nextUnits)).X;
            double right = position + (double)advance * scale;
            if (x < (position + right) / 2) return current;
            position = right;
            currentUnits = nextUnits;
        }
        return last;
    }

    private static int ScalarUnits(ReadOnlySpan<char> text, int start) =>
        char.IsHighSurrogate(text[start]) && start + 1 < text.Length && char.IsLowSurrogate(text[start + 1]) ? 2 : 1;
}
