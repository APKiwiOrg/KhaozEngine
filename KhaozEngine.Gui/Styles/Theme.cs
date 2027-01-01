using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace KhaozEngine.Gui.Styles;

/// <summary>A theme that was read completely. Nothing in it changes.</summary>
internal sealed class Theme
{
    internal const string RootStyle = "box";
    internal const string RootText = "text";

    /// <summary>The letter of an icon that the theme does not have.</summary>
    internal const int NoLetter = -1;

    private readonly Dictionary<string, int> _styleRows;
    private readonly Dictionary<string, int> _textRows;
    private readonly Dictionary<string, RawIcon> _icons;

    internal Theme(string name, ImmutableArray<ThemeFont> fonts, ImmutableArray<ThemePicture> pictures, int iconFont,
        Dictionary<string, RawIcon> icons, Dictionary<string, int> styleRows, Dictionary<string, int> textRows,
        ThemeTable ordinary, ThemeTable compact, ImmutableArray<ThemeNotice> notices)
    {
        Name = name;
        Fonts = fonts;
        Pictures = pictures;
        IconFont = iconFont;
        Ordinary = ordinary;
        Compact = compact;
        Notices = notices;
        _icons = icons;
        _styleRows = styleRows;
        _textRows = textRows;
    }

    internal string Name { get; }

    internal ImmutableArray<ThemeFont> Fonts { get; }

    internal ImmutableArray<ThemePicture> Pictures { get; }

    /// <summary>The index of the font of the icons, -1 for a theme without icons.</summary>
    internal int IconFont { get; }

    internal IEnumerable<RawIcon> Icons => _icons.Values;
    internal IReadOnlyDictionary<string, int> StyleRows => _styleRows;
    internal IReadOnlyDictionary<string, int> TextRows => _textRows;

    internal ThemeTable Ordinary { get; }

    /// <summary>The table for a small window. The rows are the same as in the ordinary one.</summary>
    internal ThemeTable Compact { get; }

    /// <summary>Hidden states, found only when the reader was asked to look for them.</summary>
    internal ImmutableArray<ThemeNotice> Notices { get; }

    /// <summary>The row of a style, or of the longest known part of its name.</summary>
    internal int StyleRow(string name, out bool known) => Row(_styleRows, name, out known);

    /// <summary>The row of a text style, or of the longest known part of its name.</summary>
    internal int TextRow(string name, out bool known) => Row(_textRows, name, out known);

    internal string? FindPart(string style, string suffix, bool text = false)
    {
        var rows = text ? _textRows : _styleRows;
        while (true)
        {
            string name = string.Concat(style, suffix);
            if (rows.ContainsKey(name)) return name;
            int dot = style.LastIndexOf('.');
            if (dot < 0) return null;
            style = style[..dot];
        }
    }

    /// <summary>The Unicode letter of an icon, or NoLetter.</summary>
    internal int Letter(string name) => _icons.TryGetValue(name, out RawIcon? icon) ? icon.Letter : NoLetter;

    // The roots stand in row 0.
    private static int Row(Dictionary<string, int> rows, string name, out bool known)
    {
        known = rows.TryGetValue(name, out int row);
        if (known) return row;
        Dictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> parts = rows.GetAlternateLookup<ReadOnlySpan<char>>();
        for (int end = name.LastIndexOf('.'); end > 0; end = name.AsSpan(0, end).LastIndexOf('.'))
            if (parts.TryGetValue(name.AsSpan(0, end), out row)) return row;
        return 0;
    }
}
