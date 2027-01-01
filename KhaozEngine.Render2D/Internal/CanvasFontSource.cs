using System;
using System.Numerics;

namespace KhaozEngine.Render2D.Internal;

internal abstract class CanvasFontSource
{
    internal abstract CanvasFontMetrics Get();
    internal abstract int Revision { get; }
}

internal readonly record struct CanvasFontMetrics(
    NativeFont Face, CanvasTextFormat Format, float PixelsPerUnit, float NativeAscent, float LineHeight,
    CanvasTextOutline Outline, CanvasTextShadows Shadows)
{
    internal float Ascent => NativeAscent / PixelsPerUnit;

    internal Vector2 Measure(ReadOnlySpan<char> text) =>
        new(Face.Measure(text, Format.Native()) / PixelsPerUnit, LineHeight);
}
