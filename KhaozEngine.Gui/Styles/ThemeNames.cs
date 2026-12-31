using System;

namespace KhaozEngine.Gui.Styles;

/// <summary>The rules for names of themes and of entries in a theme.</summary>
internal static class ThemeNames
{
    /// <summary>Small letters, figures and hyphens.</summary>
    internal static bool IsThemeName(string name) => name.Length is > 0 and <= ThemeLimits.NameLength && IsWord(name);

    /// <summary>Words of small letters, figures and hyphens, joined by single points.</summary>
    internal static bool IsEntryName(string name)
    {
        if (name.Length is 0 or > ThemeLimits.NameLength) return false;
        ReadOnlySpan<char> all = name;
        foreach (Range word in all.Split('.'))
            if (!IsWord(all[word])) return false;
        return true;
    }

    /// <summary>A text from a file, made short and free of signs that could change a log.</summary>
    internal static string Shown(string text)
    {
        bool shorter = text.Length > ThemeLimits.NameLength;
        return string.Create(shorter ? ThemeLimits.NameLength + 3 : text.Length, text, static (shown, from) =>
        {
            shown.Fill('.');
            for (int i = 0; i < Math.Min(from.Length, ThemeLimits.NameLength); i++)
                shown[i] = from[i] is >= ' ' and <= '~' ? from[i] : '?';
        });
    }

    private static bool IsWord(ReadOnlySpan<char> word) => !word.IsEmpty && !word.ContainsAnyExcept(Letters);

    private static readonly System.Buffers.SearchValues<char> Letters =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789-");
}
