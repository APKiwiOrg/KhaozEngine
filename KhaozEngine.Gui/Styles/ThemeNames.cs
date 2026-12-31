using System;
using System.Buffers;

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

    /// <summary>Whether all signs are hex figures. The parsers of .NET also take zero signs at the end.</summary>
    internal static bool IsHex(ReadOnlySpan<char> text) => !text.ContainsAnyExcept(HexFigures);

    private static bool IsWord(ReadOnlySpan<char> word) => !word.IsEmpty && !word.ContainsAnyExcept(Letters);

    private static readonly SearchValues<char> HexFigures = SearchValues.Create("0123456789abcdefABCDEF");

    private static readonly SearchValues<char> Letters =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789-");
}
