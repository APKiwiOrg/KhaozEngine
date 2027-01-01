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
    private WidgetPointerState _themeHover;
    private readonly GuiTheme _initialTheme = GuiTheme.Default;
    private string ChatStyle => StyleName ?? "chat";

    private SpriteFont? HistoryFont => Font is null ? null : WidgetPaint.PartFont(Font, _themeBatch, ChatStyle);

    private (Vector4 Padding, float ComposerHeight, float ComposerGap, float RowSpacing) ThemeLayout()
    {
        if (!WidgetMetrics.TryGet(Font, _themeBatch, ChatStyle, out var chat)) return (new Vector4(Padding), ComposerHeight, ComposerGap, RowSpacing);
        string field = Composer.StyleName ?? "chat.input";
        WidgetMetrics.TryGet(Font, _themeBatch, field, out var composer);
        float height = WidgetPaint.PartFont(Font, _themeBatch, field)!.LineHeight + composer.Vertical;
        return (chat.HasPad ? chat.Pad : new Vector4(Padding), MathF.Max(height, composer.Minimum.Y),
            chat.Gap > 0 ? chat.Gap : ComposerGap, RowSpacing);
    }

    private void DrawThemed(SpriteBatch batch, Texture2D white, WidgetPaint paint)
    {
        paint.BeginWindow(Bounds);
        var box = paint.Begin(Bounds, ChatStyle, WidgetPaint.State(selected: OwnsKeyboard, hovered: paint.Hovered(_themeHover)), ref _themeFrame,
            window: true);
        if (HistoryFont is { } font)
        {
            RefreshLayout(font, TimeZoneInfo.Local);
            paint.BeginRegion(_scroll.ContentBounds);
            try
            {
                Vector4 text = paint.Ink(box);
                var sink = new ThemeChatRowSink(paint, font, text, _initialTheme.Text, _initialTheme.TextMuted, _initialTheme.AccentBright);
                DrawHistoryRows(ref sink);
            }
            finally { paint.EndRegion(); }
        }
        Composer.Draw(batch, white);
        paint.End(box);
        paint.EndWindow();
    }

    private readonly struct ThemeChatRowSink(WidgetPaint paint, SpriteFont font, Vector4 ink, Vector4 ordinary, Vector4 muted,
        Vector4 accent) : IChatRowSink
    {
        public void DrawText(string text, Vector2 position, Color color) =>
            paint.Line(font, text, position, ToThemedColor(color), 1);

        public void DrawTextRuns(string text, ReadOnlySpan<ColoredTextRun> runs, Vector2 position) =>
            paint.Lines(font, text, runs, position, 1, 1, ordinary, muted, accent, ink);

        private Vector4 ToThemedColor(Vector4 color) => color == ordinary || color == muted || color == accent ? ink : color;
    }
}
