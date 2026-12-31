using System;
using System.Collections.Generic;

namespace KhaozEngine.Gui.Styles;

/// <summary>Finds states whose change is hidden, because a style sets the same layer only for rest.</summary>
internal static class HiddenStates
{
    private static readonly (string Name, Func<RawLook, bool> IsNamed, Func<RawLook, bool> IsTakenAway)[] Layers =
    [
        ("fill", static look => look.Fill is not null, static look => look.Fill is { Stops.Length: 0 }),
        ("picture", static look => look.Picture is not null, static look => look.Picture is { Items.Length: 0 }),
        ("cover", static look => look.Cover is not null, static look => look.Cover is { Items.Length: 0 }),
        ("light", static look => look.Light is not null, static look => look.Light is { Items.Length: 0 }),
    ];

    private static readonly StyleState[] Changing =
        [StyleState.Hover, StyleState.Pressed, StyleState.Selected, StyleState.SelectedHover, StyleState.Disabled];

    internal static List<ThemeNotice> Find(List<(string Name, RawStyle Entry, int Parent)> styles)
    {
        var notices = new List<ThemeNotice>();
        foreach ((string layer, Func<RawLook, bool> isNamed, Func<RawLook, bool> isTakenAway) in Layers)
        {
            var named = new StyleStateSet[styles.Count];
            for (int i = 0; i < styles.Count; i++)
            {
                (string name, RawStyle style, int parent) = styles[i];
                StyleStateSet above = parent < 0 ? default : named[parent];
                StyleStateSet own = Named(style, isNamed);
                named[i] = above | own;
                // The state selected.hover without an entry is selected, so naming selected is enough.
                if (own.Has(StyleState.Selected)) own = own.With(StyleState.SelectedHover);
                if (style.Look(StyleState.Rest) is not { } rest || !isNamed(rest) || isTakenAway(rest)) continue;
                foreach (StyleState state in Changing)
                    if (above.Has(state) && !own.Has(state))
                        notices.Add(new ThemeNotice(ThemeNoticeKind.StateHidden, style.Place.Theme, name, layer, StyleStates.Name(state)));
            }
        }
        return notices;
    }

    private static StyleStateSet Named(RawStyle style, Func<RawLook, bool> isNamed)
    {
        StyleStateSet named = default;
        foreach (StyleState state in Changing)
            if (style.Look(state) is { } look && isNamed(look)) named = named.With(state);
        return named;
    }
}
