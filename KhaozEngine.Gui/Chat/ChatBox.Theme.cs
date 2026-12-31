using System;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui.Chat;

public sealed partial class ChatBox
{
    /// <summary>The chat frame style name in the canvas theme, defaulting to chat.</summary>
    public string? StyleName { get; set; }

    private SpriteBatch? _themeBatch;
    private WidgetPart _themeFrame;
    private bool _themeHover;
    private string ChatStyle => StyleName ?? "chat";

    private SpriteFont? HistoryFont => Font is null ? null : WidgetPaint.PartFont(Font, _themeBatch, ChatStyle);

    private (float Padding, float ComposerHeight, float ComposerGap, float RowSpacing) ThemeLayout()
    {
        if (!WidgetMetrics.TryGet(Font, _themeBatch, ChatStyle, out var chat)) return (Padding, ComposerHeight, ComposerGap, RowSpacing);
        string field = Composer.StyleName ?? "chat.input";
        WidgetMetrics.TryGet(Font, _themeBatch, field, out var composer);
        float height = WidgetPaint.PartFont(Font, _themeBatch, field)!.LineHeight + composer.PadY * 2;
        return (chat.PadX > 0 ? chat.PadX : Padding, MathF.Max(height, composer.Minimum.Y),
            chat.Gap > 0 ? chat.Gap : ComposerGap, RowSpacing);
    }

    private void DrawThemed(SpriteBatch batch, Texture2D white, WidgetPaint paint)
    {
        paint.BeginWindow(Bounds);
        var box = paint.Begin(Bounds, ChatStyle, WidgetPaint.State(selected: OwnsKeyboard, hovered: _themeHover), ref _themeFrame,
            window: true);
        if (HistoryFont is { } font)
        {
            RefreshLayout(font, TimeZoneInfo.Local);
            paint.BeginRegion(_scroll.ContentBounds);
            try
            {
                var sink = new ThemeChatRowSink(paint, font, paint.Ink(box));
                DrawHistoryRows(ref sink);
            }
            finally { paint.EndRegion(); }
        }
        Composer.Draw(batch, white);
        paint.End(box);
        paint.EndWindow();
    }

    private readonly struct ThemeChatRowSink(WidgetPaint paint, SpriteFont font, Vector4 ink) : IChatRowSink
    {
        public void DrawText(string text, Vector2 position, Color color) =>
            paint.Line(font, text, position, color == (Color)GuiTheme.Default.Text ? ink : color, 1);

        public void DrawTextRuns(string text, ReadOnlySpan<ColoredTextRun> runs, Vector2 position) =>
            paint.Lines(font, text, runs, position, 1, 1);
    }
}
