namespace KhaozEngine.Gui.Styles;

/// <summary>The size of a unit on the screen, and the choice of the sizes for a small window.</summary>
internal static class ThemeScreen
{
    internal const float Width = 1_920;
    internal const float Height = 1_080;
    internal const float CompactWidth = 1_500;
    internal const float CompactHeight = 900;
    internal const float SmallestPlayerSize = 0.25f;
    internal const float LargestPlayerSize = 8;

    /// <summary>The pixels for one unit. A window without a size counts as one that is not larger than the design.</summary>
    internal static float Factor(float width, float height, float playerSize)
    {
        float fit = float.Min(width / Width, height / Height);
        float player = float.IsFinite(playerSize) && playerSize > 0 ? float.Clamp(playerSize, SmallestPlayerSize, LargestPlayerSize) : 1;
        return (float.IsFinite(fit) ? float.Max(fit, 1) : 1) * player;
    }

    /// <summary>Whether a window of this many pixels has room only for the compact sizes.</summary>
    internal static bool IsCompact(float width, float height, float factor) =>
        width / factor < CompactWidth || height / factor < CompactHeight;
}
