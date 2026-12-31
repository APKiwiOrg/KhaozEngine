using KhaozEngine.Primitives;

namespace KhaozEngine.Gui.Styles;

/// <summary>A name in a theme file.</summary>
internal sealed record RawName(string Value, ThemePlace Place);

/// <summary>A number, or the name of a size.</summary>
internal sealed record RawNumber(float Value, string? Alias, ThemeBounds Bounds, ThemePlace Place);

/// <summary>A colour, or the name of one.</summary>
internal sealed record RawColor(Color Value, string? Alias, ThemePlace Place);

internal sealed record RawPair(RawNumber X, RawNumber Y);

/// <summary>Four numbers in the order left, top, right, bottom, or the corners from the top left clockwise.</summary>
internal sealed record RawFour(RawNumber First, RawNumber Second, RawNumber Third, RawNumber Fourth);

internal sealed record RawFont(ThemeFolder Folder, RawName File, ThemePlace Place);

internal sealed record RawIcon(int Letter, ThemePlace Place);

/// <summary>A picture as its file describes it. Lengths are units.</summary>
internal sealed record RawPicture(ThemeFolder Folder, RawName File, ThemePlace Place, float Density, int Parts,
    ThemeEdges Cut, bool Repeats, ThemeEdges Margin, PictureFrames Frames);
