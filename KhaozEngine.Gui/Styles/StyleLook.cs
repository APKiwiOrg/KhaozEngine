using System;
using System.Numerics;
using KhaozEngine.Primitives;

namespace KhaozEngine.Gui.Styles;

/// <summary>Four lengths in units.</summary>
internal readonly record struct ThemeEdges(float Left, float Top, float Right, float Bottom)
{
    public static ThemeEdges operator +(ThemeEdges a, ThemeEdges b) =>
        new(a.Left + b.Left, a.Top + b.Top, a.Right + b.Right, a.Bottom + b.Bottom);
}

/// <summary>Four corner radii in units.</summary>
internal readonly record struct ThemeCorners(float TopLeft, float TopRight, float BottomRight, float BottomLeft);

/// <summary>A start and a count in one of the arrays that a table shares.</summary>
internal readonly record struct ThemeRun(int Start, int Count);

/// <summary>What a fill is and where its gradient starts.</summary>
internal enum FillKind : byte
{
    None,
    Plain,
    FromTop,
    FromLeft,
    FromCentre,
}

/// <summary>A plain colour, or a gradient in the shared stops.</summary>
internal readonly record struct ThemeFill(FillKind Kind, Color Color, ThemeRun Stops);

/// <summary>One colour of a gradient.</summary>
internal readonly record struct ThemeStop(float Offset, Color Color);

/// <summary>A soft shadow outside or inside a box.</summary>
internal readonly record struct ThemeShadow(Vector2 Offset, float Soft, float Spread, Color Color);

/// <summary>The sides of a box that carry a line.</summary>
[Flags]
internal enum BorderSides : byte
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8,
    All = Left | Top | Right | Bottom,
}

/// <summary>A line round a box. No sides means no line.</summary>
internal readonly record struct ThemeBorder(float Width, Color Color, BorderSides Sides, float Outside);

/// <summary>How the icon or picture that a widget draws is changed.</summary>
internal readonly record struct ThemeContent(Color Tint, float Grey, float Bright, float Opacity);

/// <summary>The finished look of one style in one state.</summary>
internal readonly record struct StyleLook
{
    internal ThemeRun Shadow { get; init; }
    internal ThemeFill Fill { get; init; }
    internal ThemeRun Picture { get; init; }
    internal ThemeRun Inner { get; init; }
    internal ThemeBorder Border { get; init; }
    internal ThemeRun Cover { get; init; }
    internal ThemeRun Light { get; init; }

    internal ThemeCorners Radius { get; init; }
    internal ThemeEdges Pad { get; init; }
    internal bool HasPad { get; init; }
    internal float Gap { get; init; }
    internal Vector2 Min { get; init; }
    internal Color Ink { get; init; }
    internal ThemeContent Content { get; init; }
    internal Vector2 Move { get; init; }

    /// <summary>The milliseconds of the change into this state.</summary>
    internal float Change { get; init; }
    internal ThemePulse Pulse { get; init; }
    internal ThemeSteps Steps { get; init; }

    /// <summary>The row of the text style in the same table.</summary>
    internal int TextRow { get; init; }

    /// <summary>The states whose pictures can be mixed with these pair by pair, each pair in one row.</summary>
    internal StyleStateSet PictureMixesWith { get; init; }

    /// <summary>The same for the cover. In a state that is not in the set the cover fades out and in.</summary>
    internal StyleStateSet CoverMixesWith { get; init; }

    /// <summary>The same for the light. In a state that is not in the set the light fades out and in.</summary>
    internal StyleStateSet LightMixesWith { get; init; }
}

/// <summary>The finished look of a text style. Lengths are units.</summary>
internal readonly record struct TextLook
{
    /// <summary>The index of the font in the theme.</summary>
    internal int Font { get; init; }
    internal float Size { get; init; }

    /// <summary>The height of a line in units.</summary>
    internal float LineHeight { get; init; }
    internal float Spacing { get; init; }

    /// <summary>How many units wider each stroke gets in all.</summary>
    internal float Thicken { get; init; }
    internal Color Color { get; init; }

    /// <summary>The width of the outline, 0 for none.</summary>
    internal float OutlineWidth { get; init; }
    internal Color OutlineColor { get; init; }
    internal bool HasShadow { get; init; }
    internal ThemeShadow Shadow { get; init; }
    internal ThemeShadow SecondShadow { get; init; }
    internal bool EqualFigures { get; init; }
    internal bool Wraps { get; init; }
    internal bool EndsWithDots { get; init; }
}
