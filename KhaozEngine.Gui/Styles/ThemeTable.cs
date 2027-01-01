using System;

namespace KhaozEngine.Gui.Styles;

/// <summary>Every finished look for one set of sizes, in arrays that the drawing reads by index.</summary>
internal sealed class ThemeTable
{
    private readonly StyleLook[] _looks;
    private readonly TextLook[] _texts;
    private readonly PlacedPicture[] _pictures;
    private readonly ThemeShadow[] _shadows;
    private readonly ThemeStop[] _stops;

    internal ThemeTable(StyleLook[] looks, TextLook[] texts, PlacedPicture[] pictures, ThemeShadow[] shadows, ThemeStop[] stops)
    {
        _looks = looks;
        _texts = texts;
        _pictures = pictures;
        _shadows = shadows;
        _stops = stops;
        HasSteps = Array.Exists(looks, static look => look.Steps.Enabled);
    }

    /// <summary>The look of a row of styles in a state. For focus these are only the layers of focus.</summary>
    internal ref readonly StyleLook Look(int styleRow, StyleState state) => ref _looks[styleRow * StyleStates.Count + (int)state];

    internal int StyleCount => _looks.Length / StyleStates.Count;
    internal bool HasSteps { get; }

    internal ref readonly TextLook Text(int textRow) => ref _texts[textRow];

    internal ReadOnlySpan<PlacedPicture> Pictures(ThemeRun run) => _pictures.AsSpan(run.Start, run.Count);

    internal ReadOnlySpan<ThemeShadow> Shadows(ThemeRun run) => _shadows.AsSpan(run.Start, run.Count);

    internal ReadOnlySpan<ThemeStop> Stops(ThemeRun run) => _stops.AsSpan(run.Start, run.Count);
}
