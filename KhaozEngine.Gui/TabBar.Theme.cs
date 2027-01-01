using KhaozEngine.Gui.Styles;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui;

public sealed partial class TabBar
{
    /// <summary>The tab style name in the canvas theme, defaulting to tab or segment.</summary>
    public string? StyleName { get; set; }

    /// <summary>The strip background style name in the canvas theme, defaulting to tab.strip.</summary>
    public string? StripStyleName { get; set; }

    private SpriteBatch? _themeBatch;
    private WidgetFrameState _themeUpdate;
    private WidgetPart _themeStrip;
    private WidgetPart[]? _themeTabs;

    private void DrawThemed(WidgetPaint paint)
    {
        if (Opacity <= 0) return;
        _themeTabs ??= new WidgetPart[_items.Length];
        var strip = paint.Begin(ContentBounds, StripStyleName ?? "tab.strip", StyleState.Rest, ref _themeStrip,
            opacity: Opacity);
        string tabStyle = StyleName ?? (UsesFixedLayout ? "tab" : "segment");
        for (int i = 0; i < _items.Length; i++)
            TabStrip.DrawThemedTab(paint, TabRect(i), tabStyle, _items[i].Label.Resolve(), _items[i].Enabled,
                i == ActiveTab, i == _hoverIndex && paint.Current(_themeUpdate), i == _pressIndex && paint.Current(_themeUpdate), Opacity, TextScale, ref _themeTabs[i], DrawsFlat, _items[i].Icon);
        paint.End(strip);
    }
}
