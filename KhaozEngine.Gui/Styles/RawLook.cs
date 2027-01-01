namespace KhaozEngine.Gui.Styles;

internal sealed record RawShadow(RawPair? Offset, RawNumber? Soft, RawNumber? Spread, RawColor Color);

/// <summary>The value of a shadow layer. No shadow takes the layer away.</summary>
internal sealed record RawShadows(RawShadow[] Items)
{
    internal static readonly RawShadows None = new([]);
}

internal sealed record RawStop(float Offset, RawColor Color);

/// <summary>The value of the fill layer. No stop takes the layer away, one is a plain colour.</summary>
internal sealed record RawFill(RawStop[] Stops, FillKind From)
{
    internal static readonly RawFill None = new([], FillKind.None);
}

internal sealed record RawPlaced(RawName Picture, PicturePlace? At, RawFour? Over, RawPair? Move, float Opacity, ThemePlace Place);

/// <summary>The value of a picture layer. No picture takes the layer away.</summary>
internal sealed record RawPictures(RawPlaced[] Items)
{
    internal static readonly RawPictures None = new([]);
}

internal sealed record RawBorder(RawNumber Width, RawColor Color, BorderSides Sides, RawNumber? Outside);

/// <summary>The value of the border layer. No line takes the layer away.</summary>
internal sealed record RawBorderLayer(RawBorder? Line)
{
    internal static readonly RawBorderLayer None = new((RawBorder?)null);
}

internal sealed record RawContent(RawColor? Tint, float Grey, float Bright, float Opacity);

/// <summary>What one state of a style names. A property that it leaves out is null.</summary>
internal sealed class RawLook
{
    internal RawShadows? Shadow { get; set; }
    internal RawFill? Fill { get; set; }
    internal RawPictures? Picture { get; set; }
    internal RawShadows? Inner { get; set; }
    internal RawBorderLayer? Border { get; set; }
    internal RawPictures? Cover { get; set; }
    internal RawPictures? Light { get; set; }

    internal RawFour? Radius { get; set; }
    internal RawFour? Pad { get; set; }
    internal RawNumber? Gap { get; set; }
    internal RawPair? Min { get; set; }
    internal RawName? Text { get; set; }
    internal RawColor? Ink { get; set; }
    internal RawContent? Content { get; set; }
    internal RawPair? Move { get; set; }
    internal RawNumber? Change { get; set; }
    internal RawPulse? Pulse { get; set; }
    internal RawSteps? Steps { get; set; }

    /// <summary>Takes every property that is still missing from the look below.</summary>
    internal void FallBackTo(RawLook? below)
    {
        if (below is null) return;
        Shadow ??= below.Shadow;
        Fill ??= below.Fill;
        Picture ??= below.Picture;
        Inner ??= below.Inner;
        Border ??= below.Border;
        Cover ??= below.Cover;
        Light ??= below.Light;
        SettingsFallBackTo(below);
    }

    /// <summary>Takes only the settings, because focus never repeats the layers of rest.</summary>
    internal void SettingsFallBackTo(RawLook? below)
    {
        if (below is null) return;
        Radius ??= below.Radius;
        Pad ??= below.Pad;
        Gap ??= below.Gap;
        Min ??= below.Min;
        Text ??= below.Text;
        Ink ??= below.Ink;
        Content ??= below.Content;
        Move ??= below.Move;
        Change ??= below.Change;
        Pulse ??= below.Pulse;
        Steps ??= below.Steps;
    }
}

/// <summary>A style as its file describes it.</summary>
internal sealed class RawStyle(ThemePlace place)
{
    private readonly RawLook?[] _looks = new RawLook?[StyleStates.Count];

    internal ThemePlace Place { get; } = place;

    internal RawName? Parent { get; set; }

    /// <summary>What the style itself names for a state, or null.</summary>
    internal RawLook? Look(StyleState state) => _looks[(int)state];

    internal RawLook LookToFill(StyleState state) => _looks[(int)state] ??= new RawLook();
}

/// <summary>The outline of a text. No line takes it away.</summary>
internal sealed record RawOutline(RawNumber? Width, RawColor? Color)
{
    internal static readonly RawOutline None = new(null, null);
}

/// <summary>A text style as its file describes it.</summary>
internal sealed class RawText(ThemePlace place)
{
    internal ThemePlace Place { get; } = place;
    internal RawName? Parent { get; set; }
    internal RawName? Font { get; set; }
    internal RawNumber? Size { get; set; }
    internal RawNumber? Line { get; set; }
    internal RawNumber? Spacing { get; set; }
    internal RawNumber? Thicken { get; set; }
    internal RawColor? Color { get; set; }
    internal RawOutline? Outline { get; set; }
    internal RawShadows? Shadow { get; set; }
    internal bool? Wraps { get; set; }
    internal bool? EndsWithDots { get; set; }

    internal void FallBackTo(RawText below)
    {
        Font ??= below.Font;
        Size ??= below.Size;
        Line ??= below.Line;
        Spacing ??= below.Spacing;
        Thicken ??= below.Thicken;
        Color ??= below.Color;
        Outline ??= below.Outline;
        Shadow ??= below.Shadow;
        Wraps ??= below.Wraps;
        EndsWithDots ??= below.EndsWithDots;
    }
}
