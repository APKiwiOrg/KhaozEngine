using System;

namespace KhaozEngine.Gui.Styles;

/// <summary>The limits that a refused theme can name.</summary>
internal enum ThemeLimit
{
    ThemeBytes,
    JsonDepth,
    NameLength,
    PathLength,
    PathParts,
    ExtendsInARow,
    Styles,
    ParentsInARow,
    AliasesInARow,
    Fonts,
    FontBytes,
    Pictures,
    PictureBytes,
    PictureSide,
    PicturePixels,
    GradientStops,
    ShadowsInALayer,
    PicturesInALayer,
}

/// <summary>The highest value that each limit still allows.</summary>
internal static class ThemeLimits
{
    internal const int ThemeBytes = 1 << 20;
    internal const int JsonDepth = 16;
    internal const int NameLength = 64;
    internal const int PathLength = 200;
    internal const int PathParts = 8;
    internal const int ExtendsInARow = 4;
    internal const int Styles = 1_000;
    internal const int ParentsInARow = 16;
    internal const int AliasesInARow = 8;
    internal const int Fonts = 8;
    internal const int FontBytes = 4 << 20;
    internal const int Pictures = 500;
    internal const int PictureBytes = 64 << 20;
    internal const int PictureSide = 4_096;
    internal const int PicturePixels = 64_000_000;
    internal const int GradientStops = 8;
    internal const int ShadowsInALayer = 2;
    internal const int PicturesInALayer = 4;

    internal static int Maximum(ThemeLimit limit) => limit switch
    {
        ThemeLimit.ThemeBytes => ThemeBytes,
        ThemeLimit.JsonDepth => JsonDepth,
        ThemeLimit.NameLength => NameLength,
        ThemeLimit.PathLength => PathLength,
        ThemeLimit.PathParts => PathParts,
        ThemeLimit.ExtendsInARow => ExtendsInARow,
        ThemeLimit.Styles => Styles,
        ThemeLimit.ParentsInARow => ParentsInARow,
        ThemeLimit.AliasesInARow => AliasesInARow,
        ThemeLimit.Fonts => Fonts,
        ThemeLimit.FontBytes => FontBytes,
        ThemeLimit.Pictures => Pictures,
        ThemeLimit.PictureBytes => PictureBytes,
        ThemeLimit.PictureSide => PictureSide,
        ThemeLimit.PicturePixels => PicturePixels,
        ThemeLimit.GradientStops => GradientStops,
        ThemeLimit.ShadowsInALayer => ShadowsInALayer,
        ThemeLimit.PicturesInALayer => PicturesInALayer,
        _ => throw new ArgumentOutOfRangeException(nameof(limit), limit, null),
    };
}
