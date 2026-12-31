using System;

namespace KhaozEngine.Gui.Styles;

/// <summary>A state of a style. Focus is drawn on top of any other.</summary>
internal enum StyleState : byte
{
    Rest,
    Hover,
    Pressed,
    Selected,
    SelectedHover,
    Disabled,
    Focus,
}

/// <summary>The names of the states in a theme file.</summary>
internal static class StyleStates
{
    internal const int Count = 7;

    private static readonly string[] Names = ["rest", "hover", "pressed", "selected", "selected.hover", "disabled", "focus"];

    internal static bool IsState(string name) => Names.AsSpan().Contains(name);

    internal static bool TryRead(string name, out StyleState state)
    {
        int index = Names.AsSpan().IndexOf(name);
        state = (StyleState)Math.Max(index, 0);
        return index >= 0;
    }

    internal static string Name(StyleState state) => Names[(int)state];
}

/// <summary>Some of the states of a style.</summary>
internal readonly record struct StyleStateSet(byte Bits)
{
    internal bool Has(StyleState state) => (Bits & (1 << (int)state)) != 0;

    internal StyleStateSet With(StyleState state) => new((byte)(Bits | (1 << (int)state)));

    public static StyleStateSet operator |(StyleStateSet left, StyleStateSet right) => new((byte)(left.Bits | right.Bits));
}
