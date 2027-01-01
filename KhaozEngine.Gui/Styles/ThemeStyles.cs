using System;
using System.Collections.Generic;

namespace KhaozEngine.Gui.Styles;

/// <summary>The number of a style name. It stays the same when another theme is loaded.</summary>
internal readonly record struct StyleNumber(int Value);

/// <summary>The number of the name of a text style.</summary>
internal readonly record struct TextNumber(int Value);

/// <summary>The number of the name of an icon.</summary>
internal readonly record struct IconNumber(int Value);

/// <summary>The theme that runs. Names become numbers once, and numbers give finished looks by index. For one thread.</summary>
internal sealed class ThemeStyles
{
    private readonly Action<ThemeNotice>? _notices;
    private readonly NumberedNames _styles = new(), _texts = new(), _icons = new();
    private ThemeTable _table;
    private bool _compact;

    /// <summary>Starts with a theme. A development build passes a receiver for notices.</summary>
    /// <exception cref="ThemeRefusedException">The theme breaks a rule of the form.</exception>
    internal ThemeStyles(ThemeLibrary library, string theme, Action<ThemeNotice>? notices = null)
        : this(ThemeReader.Read(library, theme, notices is not null), notices)
    {
    }

    internal ThemeStyles(Theme theme, Action<ThemeNotice>? notices)
    {
        _notices = notices;
        Theme = theme;
        _table = Theme.Ordinary;
        Style(Theme.RootStyle);
        Text(Theme.RootText);
        foreach (ThemeNotice notice in Theme.Notices) notices?.Invoke(notice);
    }

    internal Theme Theme { get; private set; }

    /// <summary>The table that is in use, for the shared layers of a look.</summary>
    internal ThemeTable Table => _table;

    /// <summary>Whether the sizes of a small window are in use.</summary>
    internal bool Compact
    {
        get => _compact;
        set
        {
            _compact = value;
            _table = value ? Theme.Compact : Theme.Ordinary;
        }
    }

    /// <summary>Loads another theme or the same one again. When it is refused, the theme that runs stays.</summary>
    /// <exception cref="ThemeRefusedException">The theme breaks a rule of the form.</exception>
    internal void Load(ThemeLibrary library, string theme)
    {
        Replace(ThemeReader.Read(library, theme, _notices is not null));
        ReportNotices();
    }

    internal void Replace(Theme theme)
    {
        Theme = theme;
        Compact = _compact;
        for (int i = 0; i < _styles.Count; i++) _styles.Rows[i] = Theme.StyleRow(_styles[i], out _);
        for (int i = 0; i < _texts.Count; i++) _texts.Rows[i] = Theme.TextRow(_texts[i], out _);
        for (int i = 0; i < _icons.Count; i++) _icons.Rows[i] = Theme.Letter(_icons[i]);
    }

    internal void ReportNotices()
    {
        if (_notices is null) return;
        foreach (ThemeNotice notice in Theme.Notices) _notices(notice);
        for (int i = 0; i < _styles.Count; i++) NoticeStyle(_styles[i]);
        for (int i = 0; i < _texts.Count; i++) NoticeText(_texts[i]);
        for (int i = 0; i < _icons.Count; i++) NoticeIcon(_icons[i]);
    }

    internal StyleNumber Style(string name)
    {
        if (!_styles.TryNumber(name, out int number))
        {
            number = _styles.Add(name, Theme.StyleRow(name, out _));
            NoticeStyle(name);
        }
        return new StyleNumber(number);
    }

    internal TextNumber Text(string name)
    {
        if (!_texts.TryNumber(name, out int number))
        {
            number = _texts.Add(name, Theme.TextRow(name, out _));
            NoticeText(name);
        }
        return new TextNumber(number);
    }

    internal IconNumber Icon(string name)
    {
        if (!_icons.TryNumber(name, out int number))
        {
            number = _icons.Add(name, Theme.Letter(name));
            NoticeIcon(name);
        }
        return new IconNumber(number);
    }

    internal System.Numerics.Vector4? HintInk(StyleState state)
    {
        int row = Theme.StyleRow("field.hint", out bool known);
        return known ? (System.Numerics.Vector4)_table.Look(row, state).Ink : null;
    }

    internal ref readonly StyleLook Look(StyleNumber style, StyleState state) => ref _table.Look(_styles.Rows[style.Value], state);

    internal int Row(TextNumber text) => _texts.Rows[text.Value];

    internal ref readonly TextLook Look(TextNumber text) => ref _table.Text(Row(text));

    /// <summary>The Unicode letter of an icon in the icon font, or Theme.NoLetter.</summary>
    internal int Letter(IconNumber icon) => _icons.Rows[icon.Value];

    private void NoticeStyle(string name)
    {
        if (_notices is null) return;
        Theme.StyleRow(name, out bool known);
        if (!known) _notices(new ThemeNotice(ThemeNoticeKind.StyleUnknown, Theme.Name, name));
    }

    private void NoticeText(string name)
    {
        if (_notices is null) return;
        Theme.TextRow(name, out bool known);
        if (!known) _notices(new ThemeNotice(ThemeNoticeKind.TextUnknown, Theme.Name, name));
    }

    private void NoticeIcon(string name)
    {
        if (_notices is not null && Theme.Letter(name) == Theme.NoLetter) _notices(new ThemeNotice(ThemeNoticeKind.IconUnknown, Theme.Name, name));
    }
}

/// <summary>Names in the order of their first use, each with a row that a new theme replaces.</summary>
internal sealed class NumberedNames
{
    private readonly Dictionary<string, int> _numbers = new(StringComparer.Ordinal);
    private readonly List<string> _names = [];

    internal int Count => _names.Count;

    internal string this[int number] => _names[number];

    internal int[] Rows { get; private set; } = new int[16];

    internal bool TryNumber(string name, out int number) => _numbers.TryGetValue(name, out number);

    internal int Add(string name, int row)
    {
        int number = _names.Count;
        if (number == Rows.Length)
        {
            int[] longer = new int[number * 2];
            Rows.CopyTo(longer, 0);
            Rows = longer;
        }
        _names.Add(name);
        _numbers.Add(name, number);
        Rows[number] = row;
        return number;
    }
}
