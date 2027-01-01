using System;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.Gui;

/// <summary>One named case of the detail theme. Its name says what it shows.</summary>
internal sealed record DetailCase(string Family, string Name, Action<CanvasRecordScene> Draw, int Screen = 0,
    ThemePass Pass = ThemePass.Default, bool Steady = false, bool Reduce = false, int Frames = int.MaxValue, string? Theme = CanvasRecordFixture.Detail, bool SystemCurves = false)
{
    internal CanvasCase Variant => new($"{Family}/{Name}", Screen, WidgetState.Rest, Steady: Steady, Reduce: Reduce, Pass: Pass);
}

/// <summary>A viewport with another size on each axis, which may start outside the target.</summary>
internal sealed class SkewedViewport(float scaleX, float scaleY, float offsetX, float offsetY) : IDesignViewport
{
    public int Width => 800;
    public int Height => 600;
    public float ScaleX => scaleX;
    public float ScaleY => scaleY;
    public float OffsetX => offsetX;
    public float OffsetY => offsetY;
    public Rect DesignBounds => new(0, 0, Width, Height);
    public Rect ContentBounds => DesignBounds;
    public void Update(int windowWidth, int windowHeight) { }
    public Vector2 DesignToScreen(Vector2 design) => design * new Vector2(scaleX, scaleY) + new Vector2(offsetX, offsetY);
    public Vector2 ScreenToDesign(Vector2 screen) => (screen - new Vector2(offsetX, offsetY)) / new Vector2(scaleX, scaleY);

    public Matrix4x4 GetClipProjection(int viewportWidth, int viewportHeight) => new(
        2 * scaleX / viewportWidth, 0, 0, 0,
        0, -2 * scaleY / viewportHeight, 0, 0,
        0, 0, 1, 0,
        2 * offsetX / viewportWidth - 1, 1 - 2 * offsetY / viewportHeight, 0, 1);
}
