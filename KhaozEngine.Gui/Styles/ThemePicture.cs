using System.Numerics;

namespace KhaozEngine.Gui.Styles;

/// <summary>The direction in which three parts lie.</summary>
internal enum PartsDirection : byte
{
    None,
    SideBySide,
    OneAboveTheOther,
}

/// <summary>The frames of a picture that moves. One frame stands still.</summary>
internal readonly record struct PictureFrames(int Count, int Columns, float PerSecond)
{
    internal static readonly PictureFrames One = new(1, 1, 0);

    internal int Rows => (Count + Columns - 1) / Columns;
}

/// <summary>A picture of the theme. Lengths are units, and Size leaves the margin out.</summary>
internal sealed record ThemePicture(string Name, ThemeFile File, int PixelWidth, int PixelHeight, float Density, Vector2 Size,
    ThemeEdges Margin, ThemeEdges Cut, int Parts, PartsDirection Direction, bool RepeatsMiddle, PictureFrames Frames)
{
    /// <summary>Whether both pictures cover the same pieces of the same box, so that one row can mix them.</summary>
    internal bool HasShapeOf(ThemePicture other) =>
        ReferenceEquals(this, other) || (Size == other.Size && Margin == other.Margin && Parts == other.Parts && Frames == other.Frames
            && (Parts == 1 || (Cut == other.Cut && RepeatsMiddle == other.RepeatsMiddle)));
}

/// <summary>How a placed picture gets its size.</summary>
internal enum PictureStand : byte
{
    FillsBox,
    OwnSize,
    AlongEdge,
}

/// <summary>The nine places of a picture in its box.</summary>
internal enum PicturePlace : byte
{
    TopLeft,
    Top,
    TopRight,
    Left,
    Centre,
    Right,
    BottomLeft,
    Bottom,
    BottomRight,
}

/// <summary>One picture of a layer. Over is the reach of the layer and the margin of the picture together.</summary>
internal readonly record struct PlacedPicture(int Picture, PictureStand Stand, PicturePlace At, ThemeEdges Over, Vector2 Move, float Opacity);

/// <summary>A font of the theme.</summary>
internal sealed record ThemeFont(string Name, ThemeFile File);
