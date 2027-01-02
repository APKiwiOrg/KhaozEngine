using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;

namespace KhaozEngine.Gui.Chat;

/// <summary>
/// Placement-neutral chat history and single-line composer. The host supplies design-space bounds, appends
/// entries to the retained <see cref="ChatHistory"/>, and handles submitted text through <see cref="Submitted"/>.
/// </summary>
public sealed partial class ChatBox
{
    const float Padding = 8f;
    const float ComposerHeight = 30f;
    const float ComposerGap = 6f;
    const float RowSpacing = 2f;

    // Rows drawn past each end of the history viewport. VisibleRows says why the draw keeps one.
    const int VisibleRowMargin = 1;

    readonly ChatHistory _history;
    readonly Panel _frame;
    readonly ScrollablePanel _scroll;
    readonly List<CachedRow> _rows = new();
    readonly List<string> _cachedLines = new();
    bool _composerVisible;

    ChatBoxTheme _theme = ChatBoxTheme.Default;
    ITextMeasurer? _cachedMeasurer;
    Rect _cachedBounds;
    int _cachedFontRevision;
    float _cachedWrapWidth;
    bool _cachedShowTimestamps;
    string _cachedCultureName = "";
    string _cachedTimeZoneId = "";
    InlineTextStyles? _cachedInlineStyles;
    Vector4 _cachedOrdinaryText;
    Vector4 _cachedOwnText;
    Vector4 _cachedSystemText;
    Vector4 _cachedTimestampText;

    /// <summary>The design-space rectangle occupied and reserved by the complete chatbox.</summary>
    public Rect Bounds;

    /// <summary>The font used for history and composer text. A null font leaves text drawing disabled.</summary>
    public SpriteFont? Font { get; set; }

    /// <summary>Colours used by the chatbox. Replacing the theme takes effect on the next draw.</summary>
    public ChatBoxTheme Theme
    {
        get => _theme;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _theme = value;
        }
    }

    /// <summary>Whether each entry starts with its timestamp converted to local time.</summary>
    public bool ShowTimestamps { get; set; } = true;

    /// <summary>Vertical placement for history rows that do not fill the history viewport.</summary>
    public ChatHistoryAlignment HistoryAlignment { get; set; } = ChatHistoryAlignment.Top;

    /// <summary>True while the composer owns keyboard input.</summary>
    public bool OwnsKeyboard => Composer.IsFocused;

    /// <summary>True while the composer is open and focused.</summary>
    public bool ComposerOpen => Composer.IsFocused;

    /// <summary>The localized placeholder shown while the composer is empty.</summary>
    public LocalizedText ComposerPlaceholder
    {
        get => Composer.PlaceholderContent;
        set => Composer.PlaceholderContent = value;
    }

    /// <summary>The localized, non-editable prefix drawn before the composer placeholder or text.</summary>
    public LocalizedText ComposerPrefix
    {
        get => Composer.PrefixContent;
        set => Composer.PrefixContent = value;
    }

    /// <summary>
    /// Maximum number of characters accepted by the composer. Defaults to 32. Assigning a positive value
    /// reclamps any existing composer text immediately.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not positive.</exception>
    public int MaxInputLength
    {
        get => Composer.MaxLength;
        set
        {
            if (value <= 0)
                throw new ArgumentOutOfRangeException(nameof(value), value, "Maximum input length must be positive.");

            Composer.MaxLength = value;
            Composer.SetText(Composer.Text);
        }
    }

    /// <summary>Receives each non-empty trimmed line submitted by the player.</summary>
    public Action<string>? Submitted { get; set; }

    internal TextInput Composer { get; }
    internal long CachedHistoryVersion { get; private set; } = -1;
    internal IReadOnlyList<string> CachedLines => _cachedLines;

    /// <summary>Create a chatbox over retained <paramref name="history"/> at the supplied design-space bounds.</summary>
    public ChatBox(ChatHistory history, Rect bounds, SpriteFont? font = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        _history = history;
        Bounds = bounds;
        Font = font;
        _frame = new Panel(bounds) { BorderThickness = 1f };
        _scroll = new ScrollablePanel(bounds)
        {
            BlocksPointer = true,
            ItemSpacing = RowSpacing,
        };
        Composer = new TextInput(bounds, font) { StyleName = "chat.input" };
        Composer.ThemeDefaultTextColor = _initialTheme.Text;
        SyncGeometry();
    }

    /// <summary>
    /// Reserve the complete box, update scrollback, and process composer ownership. Enter opens a closed
    /// composer. A later Enter submits and stays open. Escape clears and closes it.
    /// </summary>
    public void Update(Pointer pointer, InputState input, float dt)
    {
        ArgumentNullException.ThrowIfNull(pointer);
        ArgumentNullException.ThrowIfNull(input);

        SyncGeometry();
        if (HistoryFont is { } historyFont) RefreshLayout(historyFont, TimeZoneInfo.Local);

        _themeHover = WidgetPointerState.Read(WidgetPaint.FindTheme(Font, _themeBatch), pointer, Bounds);
        pointer.BlockRegion(Bounds);
        _scroll.Update(pointer, input, dt);
        if (!_composerVisible) return;

        bool openedThisFrame = false;
        if (!Composer.IsFocused && input.WasPressed(Key.Enter))
        {
            Composer.Focus();
            openedThisFrame = true;
        }

        if (Composer.IsFocused)
            Composer.Update(pointer, input, dt);

        if (!openedThisFrame && Composer.IsFocused && input.WasPressed(Key.Enter))
        {
            string text = Composer.Text.Trim();
            if (text.Length > 0)
                Submitted?.Invoke(text);
            Composer.SetText("");
        }

        if (Composer.IsFocused && input.WasPressed(Key.Escape))
        {
            Composer.SetText("");
            Composer.Unfocus();
        }
    }

    /// <summary>Draw the frame, clipped history rows, and composer.</summary>
    public void Draw(SpriteBatch batch, Texture2D white)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(white);

        _themeBatch = batch;
        SyncGeometry();
        ApplyTheme();
        if (WidgetPaint.TryOpen(batch, out var paint))
        {
            DrawThemed(batch, white, paint);
            return;
        }
        _frame.Draw(batch, white);

        SpriteFont? font = Font;
        if (font != null)
        {
            RefreshLayout(font, TimeZoneInfo.Local);
            _scroll.BeginClip(batch);
            var sink = new SpriteBatchChatRowSink(batch, font);
            DrawHistoryRows(ref sink);
            _scroll.EndClip(batch);
        }

        Composer.Draw(batch, white);
    }

    // The history rows of this frame, run by run, into sink. Only rows whose bounds meet the history viewport are
    // sent, plus VisibleRowMargin rows past each end, so a full scrollback costs the rows on screen rather than
    // every row the scissor would discard. Draw passes the sprite batch and tests pass a recorder, because a
    // sprite batch needs a GPU device. The layout must already be refreshed with the draw font.
    internal void DrawHistoryRows<TSink>(ref TSink sink) where TSink : IChatRowSink
    {
        VisibleRows(out int first, out int end);
        for (int i = first; i < end; i++)
            DrawRow(ref sink, i, _rows[i]);
    }

    void DrawRow<TSink>(ref TSink sink, int index, CachedRow row) where TSink : IChatRowSink
    {
        Rect bounds = RowBounds(index);
        var position = new Vector2(MathF.Floor(bounds.X), MathF.Floor(bounds.Y));

        if (row.IsRich)
        {
            if (!row.Runs.IsEmpty) sink.DrawTextRuns(row.MessageText, row.Runs.Span, position);
            return;
        }

        // Both runs were split and measured when the layout was refreshed, so a steady frame slices and measures
        // nothing. The colours are read here because a theme change takes effect on the next draw. An empty run
        // is skipped, which paints exactly what drawing it did, nothing.
        if (row.TimestampText.Length > 0)
            sink.DrawText(row.TimestampText, position, (Color)Theme.TimestampText);
        if (row.MessageText.Length == 0) return;

        position.X += row.MessageX;
        sink.DrawText(row.MessageText, position, (Color)SelectColor(row.Entry, Theme));
    }

    // The half-open range of rows whose bounds meet the history viewport, grown by VisibleRowMargin at each end
    // and clamped to the history. The margin keeps the frame identical to drawing every row: a glyph can reach
    // past its row box (an accent above the ascent, a descender below the line) and the scissor rounds to whole
    // pixels, so the row just outside the viewport can still put pixels inside it.
    void VisibleRows(out int first, out int end)
    {
        int count = _rows.Count;
        float stride = _scroll.Stride;
        if (count == 0 || !(stride > 0f))
        {
            // No rows, or no stride to divide by. A zero stride stacks every row on one line, so every row is
            // drawn, which is what the draw did before it culled.
            first = 0;
            end = count;
            return;
        }

        // Row i's top is originY + i * stride, with the sparse-space offset RowBounds applies. A bottom-aligned
        // sparse history cancels the scroll offset there, so it is cancelled here too.
        Rect content = _scroll.ContentBounds;
        float sparseSpace = SparseSpace();
        float originY = sparseSpace > 0f ? content.Y + sparseSpace : content.Y - _scroll.ScrollOffset;

        // Row i meets the viewport when its bottom is below the viewport top and its top is above the viewport
        // bottom. The first such row is the smallest i past the top bound, and the end is the first i at or past
        // the bottom bound.
        float firstMeeting = MathF.Floor((content.Y - originY - _scroll.ItemHeight) / stride) + 1f;
        float endMeeting = MathF.Ceiling((content.Bottom - originY) / stride);

        first = (int)Math.Clamp(firstMeeting - VisibleRowMargin, 0f, count);
        end = (int)Math.Clamp(endMeeting + VisibleRowMargin, first, count);
    }

    internal Rect RowBounds(int index)
    {
        Rect bounds = _scroll.ItemBounds(index);
        float sparseSpace = SparseSpace();
        if (sparseSpace <= 0f) return bounds;
        return bounds with { Y = bounds.Y + sparseSpace + _scroll.ScrollOffset };
    }

    // The space above a bottom-aligned history too short to fill the viewport, zero or less when there is none.
    // RowBounds and VisibleRows share it so the cull and the placement cannot disagree.
    float SparseSpace()
    {
        if (HistoryAlignment != ChatHistoryAlignment.Bottom || _rows.Count == 0) return 0f;

        float rowsHeight = _rows.Count * _scroll.Stride - _scroll.ItemSpacing;
        return _scroll.ContentBounds.Height - rowsHeight;
    }

    void SyncGeometry()
    {
        var (padding, composerHeight, spacing, themed) = ThemeLayout();
        _timeGap = padding.X;
        bool atEnd = _scroll.ScrollOffset >= _scroll.MaxScroll - 0.5f;
        _scroll.ItemSpacing = spacing;

        _composerVisible = !themed || (Bounds.Height >= composerHeight && Bounds.Width > 0);
        if (!_composerVisible) Composer.Unfocus();
        float historyFrameHeight = _composerVisible ? MathF.Max(0, Bounds.Height - composerHeight - ComposerGap) : Bounds.Height;
        _frame.Bounds = themed ? Bounds with { Height = historyFrameHeight } : Bounds;
        float innerWidth = MathF.Max(0f, Bounds.Width - padding.X - padding.Z);
        float historyHeight = themed
            ? MathF.Max(0f, historyFrameHeight - padding.Y - padding.W)
            : MathF.Max(0f, Bounds.Height - padding.Y - padding.W - composerHeight - ComposerGap);
        _scroll.Bounds = new Rect(Bounds.X + padding.X, Bounds.Y + padding.Y, innerWidth, historyHeight);
        if (atEnd) _scroll.ScrollTo(_scroll.MaxScroll);
        Composer.Bounds = !_composerVisible ? new Rect(Bounds.X, Bounds.Y, 0, 0) : themed
            ? new Rect(Bounds.X, Bounds.Bottom - composerHeight, Bounds.Width, composerHeight)
            : new Rect(Bounds.X + padding.X, Bounds.Bottom - padding.W - composerHeight, innerWidth, composerHeight);
        Composer.Font = Font;
    }

    void ApplyTheme()
    {
        _frame.Color = Theme.Background;
        _frame.BorderColor = Theme.Border;
        Composer.Background = Theme.ComposerBackground;
        Composer.Border = Theme.ComposerBorder;
        Composer.BorderFocused = Theme.ComposerFocusedBorder;
        Composer.TextColor = Theme.OrdinaryText;
    }

    internal void RefreshLayout(ITextMeasurer measurer, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(measurer);
        ArgumentNullException.ThrowIfNull(timeZone);
        SyncGeometry();

        string cultureName = CultureInfo.CurrentUICulture.Name;
        int revision = WidgetPaint.FontRevision(measurer);
        float wrapWidth = MathF.Max(1f, _scroll.ContentBounds.Width);
        if (CachedHistoryVersion == _history.Version
            && _cachedBounds == Bounds
            && ReferenceEquals(_cachedMeasurer, measurer)
            && _cachedFontRevision == revision
            && _cachedWrapWidth == wrapWidth
            && _cachedShowTimestamps == ShowTimestamps
            && string.Equals(_cachedCultureName, cultureName, StringComparison.Ordinal)
            && string.Equals(_cachedTimeZoneId, timeZone.Id, StringComparison.Ordinal)
            && ReferenceEquals(_cachedInlineStyles, Theme.InlineStyles)
            && _cachedOrdinaryText == Theme.OrdinaryText
            && _cachedOwnText == Theme.OwnText
            && _cachedSystemText == Theme.SystemText
            && _cachedTimestampText == Theme.TimestampText)
            return;

        _columns = measurer is SpriteFont font && WidgetPaint.FindTheme(font, _themeBatch) is not null
            ? ReadColumns(font, timeZone, wrapWidth)
            : default;
        bool wasAtBottom = CachedHistoryVersion < 0 || _scroll.ScrollOffset >= _scroll.MaxScroll - 0.5f;
        _rows.Clear();
        _cachedLines.Clear();

        foreach (ChatEntry entry in _history.Entries)
        {
            if (_columns.Author is not null)
            {
                AddThemedRows(entry, measurer, timeZone, wrapWidth);
                continue;
            }
            if (entry.MarkupContent.HasValue)
            {
                AddRichRows(entry, measurer, timeZone, wrapWidth);
                continue;
            }

            string prefix = FormatPrefix(entry, ShowTimestamps, timeZone);
            string text = FormatText(entry, ShowTimestamps, timeZone);
            List<string> lines = TextLayout.Wrap(
                measurer,
                text,
                wrapWidth,
                hardBreak: true,
                preserveSpaceRuns: true);

            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                // The stamp is split off and measured once here rather than on every draw. A first line the wrap
                // broke inside the stamp does not start with it, so it draws whole in the message colour, as before.
                _rows.Add(i == 0 && prefix.Length > 0 && line.StartsWith(prefix, StringComparison.Ordinal)
                    ? new CachedRow(entry, prefix, line[prefix.Length..], measurer.Measure(prefix).X)
                    : new CachedRow(entry, "", line, 0f));
                _cachedLines.Add(line);
            }
        }

        _scroll.ItemCount = _rows.Count;
        _scroll.ItemHeight = MathF.Max(measurer.LineHeight, _columns.LineHeight);
        _scroll.ScrollTo(wasAtBottom ? _scroll.MaxScroll : _scroll.ScrollOffset);

        CachedHistoryVersion = _history.Version;
        _cachedBounds = Bounds;
        _cachedMeasurer = measurer;
        _cachedFontRevision = revision;
        _cachedWrapWidth = wrapWidth;
        _cachedShowTimestamps = ShowTimestamps;
        _cachedCultureName = cultureName;
        _cachedTimeZoneId = timeZone.Id;
        _cachedInlineStyles = Theme.InlineStyles;
        _cachedOrdinaryText = Theme.OrdinaryText;
        _cachedOwnText = Theme.OwnText;
        _cachedSystemText = Theme.SystemText;
        _cachedTimestampText = Theme.TimestampText;
    }

    internal static string FormatPrefix(ChatEntry entry, bool showTimestamps, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        if (!showTimestamps) return "";
        return $"[{TimeText(entry, timeZone)}] ";
    }

    internal static string FormatText(ChatEntry entry, bool showTimestamps, TimeZoneInfo timeZone)
    {
        string author = entry.Author is { } value ? value.Resolve() : "";
        string authorPrefix = author.Length > 0 ? author + ": " : "";
        return FormatPrefix(entry, showTimestamps, timeZone)
            + authorPrefix
            + entry.Content.Resolve()
            + RepeatSuffix(entry);
    }

    private static string RepeatSuffix(ChatEntry entry) =>
        entry.RepeatCount > 1 ? $" ({entry.RepeatCount.ToString(CultureInfo.InvariantCulture)})" : "";

    internal static Vector4 SelectColor(ChatEntry entry, ChatBoxTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (entry.Kind == ChatEntryKind.System) return theme.SystemText;
        return entry.IsOwn ? theme.OwnText : theme.OrdinaryText;
    }

    // One wrapped line, split and measured at layout time: the stamp run (empty when the line carries none), the
    // message run (empty when the line is only the stamp), and where the message run starts after the stamp.
    readonly record struct CachedRow(ChatEntry Entry, string TimestampText, string MessageText, float MessageX,
        bool IsRich = false, ReadOnlyMemory<ColoredTextRun> Runs = default, string? Author = null);
}
