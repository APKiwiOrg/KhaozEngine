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

    private (Vector4 Padding, float Height, float Spacing, bool Themed) ThemeLayout()
    {
        if (!WidgetMetrics.TryGet(Font, _themeBatch, ChatStyle, out var chat))
            return (new Vector4(Padding), ComposerHeight, RowSpacing, false);
        string field = Composer.StyleName ?? "chat.input";
        WidgetMetrics.TryGet(Font, _themeBatch, field, out var composer);
        float height = WidgetPaint.PartFont(Font, _themeBatch, field)!.LineHeight + composer.Vertical;
        return (chat.HasPad ? chat.Pad : new Vector4(Padding), MathF.Max(height, composer.Minimum.Y), chat.Gap, true);
    }

    private float _timeGap;

    private ChatColumns _columns;

    private readonly record struct ChatColumns(SpriteFont Time, SpriteFont Author, SpriteFont Quiet, float TimeWidth, float Gap)
    {
        internal float LineHeight => Author is null ? 0 : MathF.Max(MathF.Max(Quiet.LineHeight, Author.LineHeight), TimeWidth > 0 ? Time.LineHeight : 0);
    }

    private ChatColumns ReadColumns(SpriteFont body, TimeZoneInfo zone, float lineWidth)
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
        return new(time, author, quiet, width > 0 ? MathF.Min(lineWidth * .5f, width + _timeGap) : 0, gap);
    }

    private static string TimeText(ChatEntry entry, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(entry.TimestampUtc, zone).ToString("HH:mm", CultureInfo.InvariantCulture);

    private void AddThemedRows(ChatEntry entry, ITextMeasurer body, TimeZoneInfo zone, float width)
    {
        string time = ShowTimestamps ? TimeText(entry, zone) : "";
        string? author = entry.Author?.Resolve();
        if (author?.Length == 0) author = null;
        float remaining = width - _columns.TimeWidth;
        float indent = _columns.TimeWidth;
        ITextMeasurer font = author is null ? _columns.Quiet : body;
        if (author is not null)
        {
            float prefix = _columns.Author.Measure(author).X + _columns.Gap;
            if (prefix > remaining * .5f)
            {
                author = GuiDraw.TruncateWithEllipsis(author, remaining, text => _columns.Author.Measure(text).X);
                Add("");
            }
            else indent += prefix;
        }

        float available = MathF.Max(1, width - indent);
        string repeat = RepeatSuffix(entry);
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
            _rows.Add(new(entry, time, text, indent, rich, runs, author));
            _cachedLines.Add(text);
            time = "";
            if (author is not null) author = "";
        }
    }

    private void DrawThemed(SpriteBatch batch, Texture2D white, WidgetPaint paint)
    {
        paint.BeginWindow(_frame.Bounds);
        try
        {
            var box = paint.Begin(_frame.Bounds, ChatStyle, WidgetPaint.State(selected: OwnsKeyboard, hovered: paint.Hovered(_themeHover)), ref _themeFrame, window: true);
            if (HistoryFont is { } font)
            {
                RefreshLayout(font, TimeZoneInfo.Local);
                paint.BeginRegion(_scroll.ContentBounds);
                try { DrawThemedRows(paint, box, font); }
                catch { paint.AbandonRegion(); throw; }
                paint.EndRegion();
            }
            paint.End(box);
        }
        catch { paint.AbandonWindow(); throw; }
        paint.EndWindow();
        if (_composerVisible) Composer.Draw(batch, white);
    }

    private void DrawThemedRows(WidgetPaint paint, in WidgetBox box, SpriteFont body)
    {
        Vector4 timeInk = Theme.TimestampText == _initialTheme.TextMuted ? paint.TextInk("chat.time", 1) : Theme.TimestampText;
        Vector4 labelInk = paint.TextInk("text.label", 1), quietInk = paint.TextInk("text.quiet", 1);
        Rect content = _scroll.ContentBounds;
        float stride = _scroll.Stride;
        int count = stride > 0 ? (int)Math.Clamp(MathF.Floor((content.Height + _scroll.ItemSpacing) / stride), 0, _rows.Count) : 0;
        if (count == 0) return;
        int lastStart = _rows.Count - count;
        bool atEnd = _scroll.ScrollOffset >= _scroll.MaxScroll;
        int first = atEnd ? lastStart : Math.Min((int)(_scroll.ScrollOffset / stride), lastStart);
        float top = lastStart > 0 && atEnd
            ? content.Bottom - (count * stride - _scroll.ItemSpacing)
            : content.Y + MathF.Max(0, SparseSpace());
        for (int i = first; i < first + count; i++)
        {
            CachedRow row = _rows[i];
            Vector2 origin = new(MathF.Floor(content.X), MathF.Floor(top + (i - first) * stride));
            bool hasAuthor = row.Author is not null;
            SpriteFont font = hasAuthor ? body : _columns.Quiet;
            float baseline = Baseline(font);
            if (row.TimestampText.Length > 0)
                paint.Line(_columns.Time, row.TimestampText, origin + new Vector2(0, baseline - Baseline(_columns.Time)), timeInk, 1);
            Vector4 selected = SelectColor(row.Entry, Theme);
            bool custom = selected != (row.Entry.Kind == ChatEntryKind.System ? _initialTheme.TextMuted :
                row.Entry.IsOwn ? _initialTheme.AccentBright : _initialTheme.Text);
            if (row.Author is { Length: > 0 })
                paint.Line(_columns.Author, row.Author, origin + new Vector2(_columns.TimeWidth, baseline - Baseline(_columns.Author)),
                    custom ? selected : labelInk, 1);
            Vector4 ink = custom ? selected : hasAuthor ? paint.Ink(box) : quietInk;
            origin.X += row.MessageX;
            if (row.IsRich) paint.Lines(font, row.MessageText, row.Runs.Span, origin, 1, 1, selected, replacement: ink);
            else paint.Line(font, row.MessageText, origin, ink, 1);
        }
    }

    private static float Baseline(SpriteFont font)
    {
        if (font.CanvasSource is not ThemeFontSource source) return font.Ascent;
        _ = source.Get();
        return source.Baseline;
    }
}
