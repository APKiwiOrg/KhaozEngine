namespace KhaozEngine.Gui.Styles;

/// <summary>The numbers that one field allows.</summary>
internal readonly record struct ThemeBounds(float Minimum, float Maximum, bool Whole = false)
{
    private const float Units = 4_096;

    internal static readonly ThemeBounds Length = new(0, Units);
    internal static readonly ThemeBounds Offset = new(-Units, Units);
    internal static readonly ThemeBounds WholeOffset = new(-Units, Units, Whole: true);
    internal static readonly ThemeBounds Soft = new(0, 256);
    internal static readonly ThemeBounds Line = new(0, 256);
    internal static readonly ThemeBounds Share = new(0, 1);
    internal static readonly ThemeBounds Bright = new(-1, 1);
    internal static readonly ThemeBounds Milliseconds = new(0, 10_000);
    internal static readonly ThemeBounds TextSize = new(1, 512);
    internal static readonly ThemeBounds TextLine = new(0.5f, 4);
    internal static readonly ThemeBounds TextSpacing = new(-64, 64);
    internal static readonly ThemeBounds TextOutline = new(0, 32);
    internal static readonly ThemeBounds TextShadowSoft = new(0, 8);
    internal static readonly ThemeBounds Density = new(0.25f, 16);
    internal static readonly ThemeBounds Frames = new(1, 1_024, Whole: true);
    internal static readonly ThemeBounds FramesPerSecond = new(0.1f, 120);

    internal void Check(double value, ThemePlace place, string? alias = null)
    {
        if (!double.IsFinite(value)) throw ThemeRefusedException.At(place, ThemeRefusal.NumberNotFinite, "this number is not finite.");
        if (value < Minimum || value > Maximum)
            throw ThemeRefusedException.Outside(place, ThemeRefusal.NumberOutOfRange, Minimum, Maximum, value, alias);
        if (Whole && value != double.Truncate(value))
            throw ThemeRefusedException.At(place, ThemeRefusal.NumberNotWhole, "this number must be whole.");
    }
}
