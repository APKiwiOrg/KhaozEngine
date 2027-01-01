using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui.Styles;

internal readonly partial struct WidgetPaint
{
    internal bool FrontWindow => _frame.Paint.Boxes.FrontWindow;

    internal WindowTheme HostTheme => (WindowTheme)_batch.FrameTheme!;

    internal bool BeginMotion(Rect bounds, in ThemeMotion motion) =>
        motion.Share < 1 && _batch.BeginMotion(bounds, HostTheme.MotionOffset(motion), motion.Share);

    internal void EndMotion(bool moving)
    {
        if (moving) _batch.EndMotion();
    }

    internal void CancelMotion(bool moving)
    {
        if (moving) _batch.CancelMotion();
    }

    internal void Flare(in WidgetBox box, float strength) =>
        _frame.Paint.Boxes.Flare(box.Draw with { Scissor = _batch.CanvasClipBounds }, strength);

    internal void BeginWindow(Rect bounds, bool front = true) =>
        _frame.Paint.Boxes.BeginWindow(_frame.Units(bounds), front, _batch.ScissorDepth);

    internal void EndWindow() => _frame.Paint.Boxes.EndWindow(_batch, _frame.Space.Transform);

    internal void AbandonWindow() => _frame.Paint.Boxes.AbandonWindow(_batch);

    internal void AbandonRegion() => _frame.Paint.Boxes.AbandonRegion(_batch);

    internal void ResumeAfterSprites() => _batch.OpenCanvas(out _);

    internal void BeginRegion(Rect bounds)
    {
        int depth = _batch.ScissorDepth;
        _batch.SetScissor(bounds);
        ResumeAfterSprites();
        _frame.Paint.Boxes.BeginScroll(_frame.Units(bounds), applyRows: false, scissorDepth: depth);
    }

    internal bool EndRegion() => _frame.Paint.Boxes.EndRegion(_batch);
}
