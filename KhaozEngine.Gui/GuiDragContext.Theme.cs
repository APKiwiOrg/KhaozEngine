using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui;

public sealed partial class GuiDragContext
{
    /// <summary>The drag ghost style name in the canvas theme, defaulting to drag.</summary>
    public string? StyleName { get; set; }

    private WidgetPart _ghost;
    private readonly Vector4 _defaultRejectTint = new(GuiTheme.Default.Danger.X, GuiTheme.Default.Danger.Y, GuiTheme.Default.Danger.Z, 0.35f);

    private void DrawThemed(SpriteBatch batch, Texture2D white, SpriteFont? font, WidgetPaint paint, Rect bounds)
    {
        var box = paint.Begin(bounds, StyleName ?? "drag", WidgetPaint.State(enabled: !ShowRejectOverlay),
            ref _ghost, opacity: GhostOpacity);
        if (_payload.Ghost is { } draw)
        {
            draw(batch, white, font, bounds);
            paint.ResumeAfterSprites();
        }
        if (ShowRejectOverlay && RejectTint != _defaultRejectTint)
            paint.Solid(bounds, GuiDraw.WithOpacity(RejectTint, GhostOpacity));
        paint.End(box);
    }
}
