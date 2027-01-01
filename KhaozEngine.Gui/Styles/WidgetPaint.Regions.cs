using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui.Styles;

internal readonly partial struct WidgetPaint
{
    internal bool FrontWindow => _frame.Paint.Boxes.FrontWindow;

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
