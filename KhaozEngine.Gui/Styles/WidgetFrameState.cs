using KhaozEngine.Primitives;
using KhaozEngine.Windowing;

namespace KhaozEngine.Gui.Styles;

internal readonly record struct WidgetFrameState(WindowTheme? Theme, ulong Frame)
{
    internal static WidgetFrameState From(WindowTheme? theme) => new(theme, theme?.FrameNumber ?? 0);

    internal bool Current(WindowTheme? theme) =>
        Theme is not null && ReferenceEquals(Theme, theme) && Frame <= Theme.FrameNumber && Theme.FrameNumber - Frame <= 1;
}

internal readonly record struct WidgetPointerState(WidgetFrameState Frame, bool Hovered, bool Pressed)
{
    internal static WidgetPointerState Read(WindowTheme? theme, Pointer pointer, Rect bounds) =>
        theme is null ? default : new(WidgetFrameState.From(theme), pointer.IsHoveringIn(bounds), pointer.IsPressingIn(bounds));
}

internal readonly partial struct WidgetPaint
{
    internal bool Current(WidgetFrameState state) => state.Current(_batch.FrameTheme as WindowTheme);
    internal bool Hovered(WidgetPointerState state) => state.Hovered && Current(state.Frame);
    internal bool Pressed(WidgetPointerState state) => state.Pressed && Current(state.Frame);
}
