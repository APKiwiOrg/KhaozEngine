using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Primitives;

namespace KhaozEngine.Gui.Styles;

/// <summary>Gives the colours and numbers behind their names, for one set of sizes.</summary>
internal sealed class ThemeValues
{
    private readonly Dictionary<string, Color> _colors;
    private readonly Dictionary<string, float> _sizes;

    private ThemeValues(Dictionary<string, Color> colors, Dictionary<string, float> sizes)
    {
        _colors = colors;
        _sizes = sizes;
    }

    internal static ThemeValues Ordinary(ThemeDocument document) => new(
        Flatten(document.Colors, static color => (color.Alias, color.Place), static color => color.Value, ThemeRefusal.ColorUnknown),
        FlattenSizes(document.Sizes));

    /// <summary>The same colours with the sizes of a small window laid over the ordinary ones.</summary>
    internal ThemeValues Compact(ThemeDocument document)
    {
        if (document.CompactSizes.Count == 0) return this;
        var sizes = new Dictionary<string, RawNumber>(document.Sizes, StringComparer.Ordinal);
        foreach ((string name, RawNumber size) in document.CompactSizes)
        {
            if (!sizes.ContainsKey(name))
                throw ThemeRefusedException.Named(size.Place, ThemeRefusal.SizeUnknown, name, "is no ordinary size that a small window could change.");
            sizes[name] = size;
        }
        return new ThemeValues(_colors, FlattenSizes(sizes));
    }

    internal Color Color(RawColor raw)
    {
        if (raw.Alias is null) return raw.Value;
        return _colors.TryGetValue(raw.Alias, out Color color) ? color : throw Unknown(raw.Alias, raw.Place, ThemeRefusal.ColorUnknown);
    }

    internal float Number(RawNumber raw)
    {
        if (raw.Alias is null) return raw.Value;
        if (!_sizes.TryGetValue(raw.Alias, out float value)) throw Unknown(raw.Alias, raw.Place, ThemeRefusal.SizeUnknown);
        raw.Bounds.Check(value, raw.Place, raw.Alias);
        return value;
    }

    internal float Number(RawNumber? raw, float missing) => raw is null ? missing : Number(raw);

    internal Vector2 Pair(RawPair? raw) => raw is null ? default : new Vector2(Number(raw.X), Number(raw.Y));

    internal ThemeEdges Edges(RawFour? raw) =>
        raw is null ? default : new ThemeEdges(Number(raw.First), Number(raw.Second), Number(raw.Third), Number(raw.Fourth));

    internal ThemeCorners Corners(RawFour? raw) =>
        raw is null ? default : new ThemeCorners(Number(raw.First), Number(raw.Second), Number(raw.Third), Number(raw.Fourth));

    private static Dictionary<string, float> FlattenSizes(Dictionary<string, RawNumber> sizes) =>
        Flatten(sizes, static size => (size.Alias, size.Place), static size => size.Value, ThemeRefusal.SizeUnknown);

    private static Dictionary<string, TValue> Flatten<TRaw, TValue>(Dictionary<string, TRaw> all,
        Func<TRaw, (string? Alias, ThemePlace Place)> read, Func<TRaw, TValue> value, ThemeRefusal unknown)
    {
        var flat = new Dictionary<string, TValue>(all.Count, StringComparer.Ordinal);
        foreach ((string name, TRaw first) in all)
        {
            TRaw at = first;
            HashSet<string>? seen = null;
            for (int steps = 1; read(at) is { Alias: { } next, Place: { } place }; steps++)
            {
                seen ??= new HashSet<string>(StringComparer.Ordinal) { name };
                if (!seen.Add(next)) throw ThemeRefusedException.At(place, ThemeRefusal.AliasCircle, "these names lead back to themselves.");
                if (steps > ThemeLimits.AliasesInARow) throw ThemeRefusedException.Past(read(first).Place, ThemeLimit.AliasesInARow, steps);
                if (!all.TryGetValue(next, out at!)) throw Unknown(next, place, unknown);
            }
            flat.Add(name, value(at));
        }
        return flat;
    }

    private static ThemeRefusedException Unknown(string name, ThemePlace place, ThemeRefusal reason) =>
        ThemeRefusedException.Named(place, reason, name, reason == ThemeRefusal.ColorUnknown ? "is no colour of this theme." : "is no size of this theme.");
}
