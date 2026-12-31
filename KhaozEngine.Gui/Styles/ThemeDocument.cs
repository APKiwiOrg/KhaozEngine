using System;
using System.Collections.Generic;

namespace KhaozEngine.Gui.Styles;

/// <summary>The parts of one theme file, or of several laid over each other.</summary>
internal sealed class ThemeDocument(ThemePlace place)
{
    internal ThemePlace Place { get; } = place;

    internal RawName? Extends { get; set; }

    internal Dictionary<string, RawColor> Colors { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, RawNumber> Sizes { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, RawNumber> CompactSizes { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, RawFont> Fonts { get; } = new(StringComparer.Ordinal);
    internal RawName? IconFont { get; set; }
    internal Dictionary<string, RawIcon> Icons { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, RawPicture> Pictures { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, RawText> Texts { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, RawStyle> Styles { get; } = new(StringComparer.Ordinal);

    /// <summary>Lays the entries of a nearer theme over these, name by name.</summary>
    internal void LayOver(ThemeDocument nearer)
    {
        Lay(Colors, nearer.Colors);
        Lay(Sizes, nearer.Sizes);
        Lay(CompactSizes, nearer.CompactSizes);
        Lay(Fonts, nearer.Fonts);
        IconFont = nearer.IconFont ?? IconFont;
        Lay(Icons, nearer.Icons);
        Lay(Pictures, nearer.Pictures);
        Lay(Texts, nearer.Texts);
        Lay(Styles, nearer.Styles);
    }

    internal void CheckCounts(ThemePlace place)
    {
        CheckCount(place, ThemeParts.Fonts, ThemeLimit.Fonts, Fonts.Count);
        CheckCount(place, ThemeParts.Pictures, ThemeLimit.Pictures, Pictures.Count);
        CheckCount(place, ThemeParts.Styles, ThemeLimit.Styles, Styles.Count + Texts.Count);
    }

    internal static void CheckCount(ThemePlace place, string part, ThemeLimit limit, int count)
    {
        if (count > ThemeLimits.Maximum(limit)) throw ThemeRefusedException.Past(place.Under(part), limit, count);
    }

    private static void Lay<T>(Dictionary<string, T> below, Dictionary<string, T> nearer)
    {
        foreach ((string name, T value) in nearer) below[name] = value;
    }
}
