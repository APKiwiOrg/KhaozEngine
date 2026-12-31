using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui.Styles;

internal readonly partial struct WidgetPaint
{
    internal bool FrontWindow => _frame.Paint.Boxes.FrontWindow;

    internal void BeginWindow(Rect bounds, bool front = true) => _frame.Paint.Boxes.BeginWindow(_frame.Units(bounds), front);

    internal void EndWindow()
    {
        ResumeAfterSprites();
        _frame.Paint.Boxes.EndWindow();
    }

    internal void ResumeAfterSprites() => _batch.OpenCanvas(out _);

    internal void BeginRegion(Rect bounds)
    {
        _batch.SetScissor(bounds);
        ResumeAfterSprites();
        _frame.Paint.Boxes.BeginScroll(_frame.Units(bounds), applyRows: false);
    }

    internal void EndRegion()
    {
        _frame.Paint.Boxes.EndScroll();
        _batch.ClearScissor();
        ResumeAfterSprites();
    }
}
