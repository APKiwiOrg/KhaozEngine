using System;
using System.Collections.Generic;
using System.Globalization;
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

    private ChatColumns _columns;

    private readonly record struct ChatColumns(SpriteFont Time, SpriteFont Author, SpriteFont Quiet, float TimeWidth, float Gap)
    {
        internal float LineHeight => Author is null ? 0 : MathF.Max(MathF.Max(Quiet.LineHeight, Author.LineHeight), TimeWidth > 0 ? Time.LineHeight : 0);
    }

    private ChatColumns ReadColumns(SpriteFont body, TimeZoneInfo zone)
    {
        SpriteFont time = WidgetPaint.TextFont(body, _themeBatch, "chat.time")!;
        SpriteFont author = WidgetPaint.TextFont(body, _themeBatch, "text.label")!;
        SpriteFont quiet = WidgetPaint.TextFont(body, _themeBatch, "text.quiet")!;
        float gap = body.Measure(" ").X;
        float width = 0;
        if (ShowTimestamps)
        {
            foreach (ChatEntry entry in _history.Entries)
                width = MathF.Max(width, time.Measure(TimeText(entry, zone)).X);
        }
        return new(time, author, quiet, width > 0 ? width + gap : 0, gap);
    }

    private static string TimeText(ChatEntry entry, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(entry.TimestampUtc, zone).ToString("HH:mm", CultureInfo.InvariantCulture);

    private void AddThemedRows(ChatEntry entry, ITextMeasurer body, TimeZoneInfo zone, float width)
    {
        string time = ShowTimestamps ? TimeText(entry, zone) : "";
        string author = entry.Author?.Resolve() ?? "";
        float authorWidth = author.Length == 0 ? 0 : _columns.Author.Measure(author).X + _columns.Gap;
        float indent = MathF.Min(MathF.Max(0, width - 1), _columns.TimeWidth + authorWidth);
        ITextMeasurer font = author.Length == 0 ? _columns.Quiet : body;
        float available = MathF.Max(1, width - indent);
        string repeat = RepeatSuffix(entry);
        bool firstLine = true;
        if (entry.MarkupContent is { } markup)
        {
            var runs = new List<ColoredTextRun>();
            Vector4 ink = SelectColor(entry, Theme);
            foreach (var run in InlineMarkup.Resolve(markup, Theme.InlineStyles ?? InlineTextStyles.Empty, ink))
                AddRun(runs, run.Text, run.Color);
            AddRun(runs, repeat, ink);
            foreach (var line in ColoredTextLayout.Wrap(font, runs.ToArray(), available, hardBreak: true))
                Add(line.Text, line.Runs, true);
        }
        else
        {
            foreach (var line in TextLayout.Wrap(font, entry.Content.Resolve() + repeat, available, hardBreak: true, preserveSpaceRuns: true))
                Add(line);
        }

        void Add(string text, ReadOnlyMemory<ColoredTextRun> runs = default, bool rich = false)
        {
            _rows.Add(new(entry, time, text, indent, rich, runs, author, firstLine));
            _cachedLines.Add(text);
            time = "";
            firstLine = false;
        }
    }

    private void DrawThemed(SpriteBatch batch, Texture2D white, WidgetPaint paint)
    {
        paint.BeginWindow(Bounds);
        try
        {
            var box = paint.Begin(Bounds, ChatStyle, WidgetPaint.State(selected: OwnsKeyboard, hovered: paint.Hovered(_themeHover)), ref _themeFrame, window: true);
            if (HistoryFont is { } font)
            {
                RefreshLayout(font, TimeZoneInfo.Local);
                paint.BeginRegion(_scroll.ContentBounds);
                try { DrawThemedRows(paint, box, font); }
                catch { paint.AbandonRegion(); throw; }
                paint.EndRegion();
            }
            Composer.Draw(batch, white);
            paint.End(box);
        }
        catch { paint.AbandonWindow(); throw; }
        paint.EndWindow();
    }

    private void DrawThemedRows(WidgetPaint paint, in WidgetBox box, SpriteFont body)
    {
        Vector4 timeInk = Theme.TimestampText == _initialTheme.TextMuted ? paint.TextInk("chat.time", 1) : Theme.TimestampText;
        Vector4 labelInk = paint.TextInk("text.label", 1), quietInk = paint.TextInk("text.quiet", 1);
        VisibleRows(out int first, out int end);
        for (int i = first; i < end; i++)
        {
            CachedRow row = _rows[i];
            Rect bounds = RowBounds(i);
            Vector2 origin = new(MathF.Floor(bounds.X), MathF.Floor(bounds.Y));
            if (row.TimestampText.Length > 0)
                paint.Line(_columns.Time, row.TimestampText, origin, timeInk, 1);
            bool hasAuthor = row.Author is { Length: > 0 };
            Vector4 selected = SelectColor(row.Entry, Theme);
            bool custom = selected != (row.Entry.Kind == ChatEntryKind.System ? _initialTheme.TextMuted :
                row.Entry.IsOwn ? _initialTheme.AccentBright : _initialTheme.Text);
            if (hasAuthor && row.FirstLine)
                paint.Line(_columns.Author, row.Author, origin + new Vector2(_columns.TimeWidth, 0), custom ? selected : labelInk, 1);
            Vector4 ink = custom ? selected : hasAuthor ? paint.Ink(box) : quietInk;
            SpriteFont font = hasAuthor ? body : _columns.Quiet;
            origin.X += row.MessageX;
            if (row.IsRich) paint.Lines(font, row.MessageText, row.Runs.Span, origin, 1, 1, selected, replacement: ink);
            else paint.Line(font, row.MessageText, origin, ink, 1);
        }
    }
}
