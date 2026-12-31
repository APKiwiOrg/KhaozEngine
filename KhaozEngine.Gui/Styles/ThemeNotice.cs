namespace KhaozEngine.Gui.Styles;

/// <summary>What a theme writer should look at in a development build.</summary>
internal enum ThemeNoticeKind
{
    /// <summary>A style names a layer for rest and hides the change that a parent makes in a state.</summary>
    StateHidden,
    /// <summary>The theme has no style with this name.</summary>
    StyleUnknown,
    /// <summary>The theme has no text style with this name.</summary>
    TextUnknown,
    /// <summary>The theme has no icon with this name.</summary>
    IconUnknown,
}

/// <summary>One notice. Theme is the theme whose file holds the style, or the one that runs for an unknown name.</summary>
internal readonly record struct ThemeNotice(ThemeNoticeKind Kind, string Theme, string Name, string? Layer = null, string? State = null)
{
    public override string ToString() => Kind switch
    {
        ThemeNoticeKind.StateHidden =>
            $"Theme {Theme}, {ThemeLibrary.FileName}, style {Name}: {Layer} is set for rest and not for {State}, where a parent changes it.",
        ThemeNoticeKind.StyleUnknown => $"Theme {Theme} has no style {Name}.",
        ThemeNoticeKind.TextUnknown => $"Theme {Theme} has no text style {Name}.",
        _ => $"Theme {Theme} has no icon {Name}.",
    };
}
