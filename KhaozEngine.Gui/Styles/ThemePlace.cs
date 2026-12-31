using System.Text;

namespace KhaozEngine.Gui.Styles;

/// <summary>The way of keys from the top of a theme file to one value.</summary>
internal sealed class ThemePlace
{
    private readonly ThemePlace? _outer;
    private readonly int _index = -1;

    internal ThemePlace(string theme)
    {
        Theme = theme;
        Key = "";
    }

    private ThemePlace(ThemePlace outer, string key, int index)
    {
        _outer = outer;
        _index = index;
        Theme = outer.Theme;
        Key = key;
    }

    internal string Theme { get; }

    internal string Key { get; }

    internal ThemePlace Under(string key) => new(this, key, -1);

    internal ThemePlace At(int index) => new(this, Key, index);

    internal ThemeSpot Spot()
    {
        if (_outer is null) return default;
        ThemeSpot outer = _outer.Spot();
        if (_index >= 0) return outer with { Field = $"{outer.Field}[{_index}]" };
        string key = ThemeNames.Shown(Key);
        if (outer.Part is null) return outer with { Part = key };
        if (outer.Name is null) return outer with { Name = key };
        if (outer is { Part: ThemeParts.Styles, State: null, Field: null } && StyleStates.IsState(Key)) return outer with { State = key };
        return outer with { Field = outer.Field is null ? key : $"{outer.Field}.{key}" };
    }
}

/// <summary>The part, entry, state and field of a value in a theme file.</summary>
internal readonly record struct ThemeSpot(string? Part, string? Name, string? State, string? Field)
{
    public override string ToString()
    {
        var text = new StringBuilder();
        foreach (string? key in (string?[])[Part, Name, State, Field])
        {
            if (key is null) continue;
            if (text.Length > 0) text.Append(' ');
            text.Append(key);
        }
        return text.ToString();
    }
}

/// <summary>The names of the parts of a theme file.</summary>
internal static class ThemeParts
{
    internal const string Format = "format";
    internal const string Extends = "extends";
    internal const string Colors = "colors";
    internal const string Sizes = "sizes";
    internal const string Fonts = "fonts";
    internal const string Icons = "icons";
    internal const string Pictures = "pictures";
    internal const string Texts = "texts";
    internal const string Styles = "styles";
}
