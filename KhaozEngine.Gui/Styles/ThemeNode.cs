using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using KhaozEngine.Primitives;

namespace KhaozEngine.Gui.Styles;

/// <summary>One JSON value of a theme file with its place. Every read checks the form or refuses.</summary>
internal readonly struct ThemeNode(JsonElement element, ThemePlace place)
{
    internal ThemePlace Place { get; } = place;

    internal string Key => Place.Key;

    internal bool IsList => element.ValueKind == JsonValueKind.Array;

    internal bool IsObject => element.ValueKind == JsonValueKind.Object;

    /// <summary>The number of keys or entries, known without reading them.</summary>
    internal int Count => IsObject ? element.GetPropertyCount() : IsList ? element.GetArrayLength() : 0;

    internal bool Is(string word) => element.ValueKind == JsonValueKind.String && element.ValueEquals(word);

    internal List<ThemeNode> Fields()
    {
        Want(JsonValueKind.Object, "an object");
        var fields = new List<ThemeNode>(element.GetPropertyCount());
        var seen = new HashSet<string>(element.GetPropertyCount(), StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            string key = property.Name;
            ThemePlace at = Place.Under(key);
            if (key.Length > ThemeLimits.NameLength) throw ThemeRefusedException.Past(at, ThemeLimit.NameLength, key.Length);
            if (!seen.Add(key)) throw Twice(at);
            fields.Add(new ThemeNode(property.Value, at));
        }
        return fields;
    }

    /// <summary>The fields of an object whose keys the author chooses.</summary>
    internal List<ThemeNode> Entries()
    {
        List<ThemeNode> fields = Fields();
        foreach (ThemeNode field in fields)
            if (!ThemeNames.IsEntryName(field.Key))
                throw ThemeRefusedException.At(field.Place, ThemeRefusal.NameForm, "a name has words of small letters, figures and hyphens, joined by points.");
        return fields;
    }

    internal ThemeNode[] Items(int minimum, int maximum)
    {
        Want(JsonValueKind.Array, "a list");
        int count = element.GetArrayLength();
        if (count < minimum || count > maximum) throw ThemeRefusedException.Outside(Place, ThemeRefusal.ValueCount, minimum, maximum, count);
        var items = new ThemeNode[count];
        int index = 0;
        foreach (JsonElement item in element.EnumerateArray())
        {
            items[index] = new ThemeNode(item, Place.At(index));
            index++;
        }
        return items;
    }

    /// <summary>One value, or a list from one value up to a limit.</summary>
    internal ThemeNode[] OneOrMore(ThemeLimit limit)
    {
        if (!IsList) return [this];
        int maximum = ThemeLimits.Maximum(limit);
        if (Count > maximum) throw ThemeRefusedException.Past(Place, limit, Count);
        return Items(1, maximum);
    }

    internal string Text()
    {
        Want(JsonValueKind.String, "a text");
        return element.GetString()!;
    }

    internal RawName Name() => new(Text(), Place);

    internal bool Flag()
    {
        if (element.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Kind("true or false");
        return element.GetBoolean();
    }

    /// <summary>A number that stands in the file itself.</summary>
    internal float Number(ThemeBounds bounds)
    {
        Want(JsonValueKind.Number, "a number");
        if (!element.TryGetDouble(out double value)) value = double.NaN;
        bounds.Check(value, Place);
        return (float)value;
    }

    /// <summary>A number, or the name of a size.</summary>
    internal RawNumber Size(ThemeBounds bounds) =>
        Alias() is { } name ? new RawNumber(0, name, bounds, Place) : new RawNumber(Number(bounds), null, bounds, Place);

    /// <summary>A colour, or the name of one.</summary>
    internal RawColor Color()
    {
        if (Alias() is { } name) return new RawColor(default, name, Place);
        string text = Text();
        if (text.Length is not (7 or 9) || text[0] != '#' || !ThemeNames.IsHex(text.AsSpan(1)))
            throw ThemeRefusedException.Named(Place, ThemeRefusal.ColorForm, text, "is neither #rrggbb nor #rrggbbaa.");
        uint value = uint.Parse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        if (text.Length == 7) value = (value << 8) | 0xFF;
        return new RawColor(Primitives.Color.FromBytes((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value), null, Place);
    }

    internal RawPair Pair(ThemeBounds bounds)
    {
        ThemeNode[] items = Items(2, 2);
        return new RawPair(items[0].Size(bounds), items[1].Size(bounds));
    }

    internal RawFour Four(ThemeBounds bounds)
    {
        ThemeNode[] items = Items(4, 4);
        return new RawFour(items[0].Size(bounds), items[1].Size(bounds), items[2].Size(bounds), items[3].Size(bounds));
    }

    /// <summary>One number for all four, or a list of four.</summary>
    internal RawFour OneOrFour(ThemeBounds bounds)
    {
        if (IsList) return Four(bounds);
        RawNumber one = Size(bounds);
        return new RawFour(one, one, one, one);
    }

    /// <summary>The position of a word in the list of allowed words.</summary>
    internal int Word(ReadOnlySpan<string> words)
    {
        string text = Text();
        int index = words.IndexOf(text);
        return index >= 0 ? index : throw ThemeRefusedException.Named(Place, ThemeRefusal.WordUnknown, text, $"is none of {string.Join(", ", words)}.");
    }

    internal ThemeRefusedException Unknown() =>
        ThemeRefusedException.At(Place, ThemeRefusal.KeyUnknown, "the form has no such key here.");

    internal ThemeRefusedException Missing(string key) =>
        ThemeRefusedException.At(Place.Under(key), ThemeRefusal.ValueMissing, "this value must be given.");

    internal static ThemeRefusedException Twice(ThemePlace place) =>
        ThemeRefusedException.At(place, ThemeRefusal.KeyTwice, "this value is given twice.");

    private string? Alias()
    {
        if (element.ValueKind != JsonValueKind.String) return null;
        string text = element.GetString()!;
        if (!text.StartsWith('$')) return null;
        return ThemeNames.IsEntryName(text[1..])
            ? text[1..]
            : throw ThemeRefusedException.Named(Place, ThemeRefusal.NameForm, text, "does not name a colour or size.");
    }

    private void Want(JsonValueKind kind, string prose)
    {
        if (element.ValueKind != kind) throw Kind(prose);
    }

    private ThemeRefusedException Kind(string prose) => ThemeRefusedException.At(Place, ThemeRefusal.ValueKind, $"this must be {prose}.");
}
