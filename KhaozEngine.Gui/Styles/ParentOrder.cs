using System;
using System.Collections.Generic;

namespace KhaozEngine.Gui.Styles;

/// <summary>Puts the entries of a part so that every parent stands before its children.</summary>
internal static class ParentOrder
{
    /// <summary>The entries in order, each with the position of its parent, which is -1 for the root.</summary>
    internal static List<(string Name, T Entry, int Parent)> Of<T>(Dictionary<string, T> entries, string root, ThemePlace part,
        Func<T, RawName?> parentOf) where T : class
    {
        if (!entries.TryGetValue(root, out T? first))
            throw ThemeRefusedException.At(part.Under(root), ThemeRefusal.RootMissing, "every theme needs this entry, because all others end at it.");
        if (parentOf(first) is { } above) throw Circle(above.Place);

        var ordered = new List<(string Name, T Entry, int Parent)>(entries.Count) { (root, first, -1) };
        var done = new Dictionary<string, (int Position, int Parents)>(StringComparer.Ordinal) { [root] = (0, 0) };
        var way = new List<(string Name, T Entry)>();
        var onWay = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string start, T entry) in entries)
        {
            if (done.ContainsKey(start)) continue;
            way.Clear();
            onWay.Clear();
            string name = start;
            T at = entry;
            while (!done.ContainsKey(name))
            {
                way.Add((name, at));
                onWay.Add(name);
                RawName? parent = parentOf(at);
                name = parent?.Value ?? root;
                if (onWay.Contains(name)) throw Circle(parent!.Place);
                if (!entries.TryGetValue(name, out at!))
                    throw ThemeRefusedException.Named(parent!.Place, ThemeRefusal.ParentUnknown, name, "is no entry of this part.");
            }
            (int position, int parents) = done[name];
            for (int i = way.Count - 1; i >= 0; i--)
            {
                (string child, T childEntry) = way[i];
                parents++;
                if (parents > ThemeLimits.ParentsInARow)
                    throw ThemeRefusedException.Past(parentOf(childEntry)?.Place ?? part.Under(child), ThemeLimit.ParentsInARow, parents);
                ordered.Add((child, childEntry, position));
                position = ordered.Count - 1;
                done.Add(child, (position, parents));
            }
        }
        return ordered;
    }

    private static ThemeRefusedException Circle(ThemePlace place) =>
        ThemeRefusedException.At(place, ThemeRefusal.ParentCircle, "these parents lead back to the same entry.");
}
