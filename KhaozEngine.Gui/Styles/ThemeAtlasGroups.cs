using System;
using System.Collections.Generic;

namespace KhaozEngine.Gui.Styles;

internal sealed class ThemeAtlasGroups
{
    private readonly int[] _parents;

    internal ThemeAtlasGroups(Theme theme)
    {
        _parents = new int[theme.Pictures.Length];
        for (int i = 0; i < _parents.Length; i++) _parents[i] = i;
        Connect(theme.Ordinary);
        if (!ReferenceEquals(theme.Ordinary, theme.Compact)) Connect(theme.Compact);
    }

    internal IEnumerable<List<int>> Groups()
    {
        var groups = new Dictionary<int, List<int>>();
        for (int i = 0; i < _parents.Length; i++)
        {
            int root = Root(i);
            if (!groups.TryGetValue(root, out List<int>? members)) groups.Add(root, members = []);
            members.Add(i);
        }
        return groups.Values;
    }

    private int Root(int index)
    {
        while (_parents[index] != index)
        {
            _parents[index] = _parents[_parents[index]];
            index = _parents[index];
        }
        return index;
    }

    private void Connect(ThemeTable table)
    {
        for (int style = 0; style < table.StyleCount; style++)
        {
            for (StyleState state = StyleState.Rest; state < StyleState.Focus; state++)
            {
                ref readonly StyleLook from = ref table.Look(style, state);
                for (StyleState next = state + 1; next < StyleState.Focus; next++)
                {
                    ref readonly StyleLook to = ref table.Look(style, next);
                    if (from.PictureMixesWith.Has(next)) Pair(table, from.Picture, to.Picture);
                    if (from.CoverMixesWith.Has(next)) Pair(table, from.Cover, to.Cover);
                    if (from.LightMixesWith.Has(next)) Pair(table, from.Light, to.Light);
                }
            }
        }
    }

    private void Pair(ThemeTable table, ThemeRun from, ThemeRun to)
    {
        if (from == to) return;
        ReadOnlySpan<PlacedPicture> first = table.Pictures(from), second = table.Pictures(to);
        for (int i = 0; i < first.Length; i++)
            _parents[Root(first[i].Picture)] = Root(second[i].Picture);
    }
}
