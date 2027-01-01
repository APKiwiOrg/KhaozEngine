using System;
using System.Numerics;
using System.Threading.Tasks;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Windowing;

namespace KhaozEngine.Gui.Styles;

/// <summary>The live theme, fonts and layout settings for one window or drawing batch.</summary>
public sealed class WindowTheme : IFrameTheme
{
#if DEBUG
    private const bool DevelopmentBuild = true;
#else
    private const bool DevelopmentBuild = false;
#endif

    private readonly record struct Mistake(ThemeRefusal Reason, string Theme, string File, string? Part,
        string? Name, string? State, string? Field, string? Value, long? Line, long? Column);

    private readonly SpriteBatch _batch;
    private readonly ThemeLibrary _library;
    private readonly ILogger _log;
    private readonly bool _development;
    private ThemeFramePaint? _paint;
    private ThemeFontCache? _fonts;
    private Mistake? _lastMistake;
    private double _clock, _nextFileCheck;
    private bool _steady, _started, _disposed, _reportedScope;

    internal WindowTheme(SpriteBatch batch, ThemeLibrary library, string name, ILogger? log = null,
        bool development = DevelopmentBuild)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(name);
        if (batch.FrameTheme is not null) throw new InvalidOperationException("The batch already has a theme.");
        if (!GpuRecording.CanOpen(batch.Device)) throw new InvalidOperationException("Create the theme between frames.");

        _batch = batch;
        _library = library;
        _log = log ?? Log.For<WindowTheme>();
        _development = development;
        var first = PreparedTheme.Read(library, name, 1, development, [], null, keepImages: true);
        Assets = new ThemeAssets(batch.Device, first, development ? ReportNotice : null);
        batch.FrameTheme = this;
    }

    /// <summary>Attaches a registered theme to a window surface.</summary>
    public static WindowTheme Attach(Render2DSurface surface, ThemeLibrary library, string name)
    {
        ArgumentNullException.ThrowIfNull(surface);
        return Attach(surface.Batch, library, name);
    }

    /// <summary>Attaches a registered theme to a sprite batch.</summary>
    public static WindowTheme Attach(SpriteBatch batch, ThemeLibrary library, string name) => new(batch, library, name);

    /// <summary>Multiplies the theme size chosen for the framebuffer.</summary>
    public float PlayerSize
    {
        get => _playerSize;
        set => _playerSize = float.IsFinite(value) && value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>Reduces motion in the theme.</summary>
    public bool ReduceMotion { get; set; }

    /// <summary>Holds pulses and animated artwork still without removing transitions.</summary>
    public bool SteadyGlow { get; set; }

    private float _playerSize = 1;

    /// <summary>Prepares a frame in a custom loop before recording its commands.</summary>
    public void BeginFrame(Frame frame, double milliseconds, float pixelsPerUnit = 1) =>
        BeginFrame(frame.Width, frame.Height, milliseconds, pixelsPerUnit);

    /// <summary>Prepares a frame on a custom target using its framebuffer size and pass scale.</summary>
    public void BeginFrame(int width, int height, double milliseconds, float pixelsPerUnit = 1) =>
        BeginFrame(width, height, PlayerSize, milliseconds, ReduceMotion, new(pixelsPerUnit));

    void IFrameTheme.Prepare(int width, int height, double milliseconds, float defaultScale, float points, float design) =>
        BeginFrame(width, height, PlayerSize, milliseconds, ReduceMotion, new(defaultScale, points, design));

    internal ThemeAssets Assets { get; }
    internal float Factor => Assets.DrawingFactor;
    internal double Clock => _clock;
    internal bool Steady => _steady || SteadyGlow;
    internal bool SnapControls => _steady && !Assets.Styles.Table.HasSteps;
    internal Vector2 MotionOffset(in ThemeMotion motion) => _steady ? Vector2.Zero : motion.Offset * Factor;
    internal ThemeSteps Steps(string style)
    {
        var styles = Assets.Styles;
        ThemeSteps steps = styles.Look(styles.Style(style), StyleState.Rest).Steps;
        return _steady && steps.Enabled ? steps with { Come = 100, From = default, Go = 100, Flare = 0 } : steps;
    }
    internal ThemePassScales PassScales { get; private set; } = ThemePassScales.Identity;
    internal bool IsDisposed => _disposed;
    internal bool Started => _started && !_disposed;
    internal ulong FrameNumber { get; private set; }

    internal void ReportScope()
    {
        if (_reportedScope) return;
        _reportedScope = true;
        _log.Warn("A theme window ended with an open clip or a theme scope was closed out of order.");
    }

    /// <summary>Returns a borrowed font that follows theme and scale changes.</summary>
    public SpriteFont Font(string textStyle) => Font(textStyle, ThemePass.Default);

    internal SpriteFont Font(string style, ThemePass pass) =>
        (_fonts ??= new(this, _batch)).Text(style, pass);

    internal SpriteFont PartFont(string style, ThemePass pass, bool equalFigures = false, StyleState state = StyleState.Rest) =>
        (_fonts ??= new(this, _batch)).Part(style, pass, equalFigures, state);

    /// <summary>Returns the frame geometry for a themed window and its title band.</summary>
    public PanelFrameMetrics Frame(string style = "window")
    {
        var defaults = PanelFrameMetrics.Default;
        if (!WidgetMetrics.TryGet(this, style, out var window)) return defaults;
        WidgetMetrics.TryGet(this, "window.title", out var title);
        WidgetMetrics.TryGet(this, "window.close", out var close);
        WidgetMetrics.TryGet(this, "window.footer", out var footer);
        float side = Math.Max(defaults.CloseSize, Math.Max(close.Minimum.X, close.Minimum.Y));
        return defaults with
        {
            Insets = window.HasPad ? window.Pad : null,
            TitleHeight = Math.Max(side + title.Vertical, Math.Max(title.Minimum.Y, Font("text.title").LineHeight + title.Vertical)),
            CloseSize = side,
            FooterHeight = Math.Max(footer.Minimum.Y, PartFont("window.footer", ThemePass.Default).LineHeight + footer.Vertical),
            TextPad = title.HasPad ? title.Pad.X : defaults.TextPad,
        };
    }

    internal Task? PendingPreparation => Assets.PendingPreparation;

    internal void BeginFrame(Frame frame, float playerSize, double milliseconds, bool steady, ThemePassScales? passes = null) =>
        BeginFrame(frame.Width, frame.Height, playerSize, milliseconds, steady, passes);

    internal void BeginFrame(int width, int height, float playerSize, double milliseconds, bool steady, ThemePassScales? passes = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!double.IsFinite(milliseconds) || milliseconds < 0) throw new ArgumentOutOfRangeException(nameof(milliseconds));
        if (!GpuRecording.CanOpen(_batch.Device)) throw new InvalidOperationException("Prepare the theme before recording the frame.");
        PassScales = passes ?? ThemePassScales.Identity;
        bool applied = ApplyReady();
        _clock = milliseconds;
        _steady = steady;

        float factor = ThemeScreen.Factor(width, height, playerSize);
        bool factorChanged = Assets.DrawingFactor != factor;
        Assets.FrameFactor = factor;
        Assets.Styles.Compact = ThemeScreen.IsCompact(width, height, factor);
        if (Assets.Factor != factor && Assets.Styles.Theme.Pictures.Length != 0 &&
            (factorChanged || applied && Assets.PendingPreparation is null))
            _ = Assets.Resize(factor);
        if (!_started)
        {
            _started = true;
            _nextFileCheck = milliseconds + 1000;
        }
        if (_development && milliseconds >= _nextFileCheck && Assets.PendingPreparation is null)
        {
            _nextFileCheck = milliseconds + 1000;
            _ = Assets.CheckForChanges(_library, factor);
        }

        FrameNumber++;
        if (_paint?.Boxes.BeginFrame(Assets, milliseconds, Steady, SnapControls) == true) ReportScope();
    }

    private bool ApplyReady()
    {
        try
        {
            if (!Assets.ApplyReady()) return false;
            _lastMistake = null;
            return true;
        }
        catch (ThemeRefusedException error)
        {
            var mistake = new Mistake(error.Reason, error.Theme, error.File, error.Part, error.Name,
                error.State, error.Field, error.Value, error.Line, error.Column);
            if (mistake != _lastMistake)
            {
                _lastMistake = mistake;
                _log.Warn(error.Message, error);
            }
            return false;
        }
    }

    private void ReportNotice(ThemeNotice notice) => _log.Warn(notice.ToString());

    internal static bool TryOpen(SpriteBatch batch, out ThemeFrame frame)
    {
        if (batch.FrameTheme is WindowTheme { Started: true } theme &&
            batch.OpenCanvas(out CanvasPassSpace space) is { } rows)
        {
            if (theme._paint is null)
            {
                theme._paint = new ThemeFramePaint(rows);
                theme._paint.Boxes.BeginFrame(theme.Assets, theme.Clock, theme.Steady, theme.SnapControls);
            }
            frame = new(theme.Assets, theme._paint, space);
            return true;
        }
        frame = default;
        return false;
    }

    /// <summary>Detaches the theme and releases its resources.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        if (!GpuRecording.CanOpen(_batch.Device)) throw new InvalidOperationException("Dispose the window theme between frames.");
        Assets.Dispose();
        _disposed = true;
        if (ReferenceEquals(_batch.FrameTheme, this)) _batch.FrameTheme = null;
    }
}

internal sealed class ThemeFramePaint(CanvasRows rows)
{
    internal CanvasRows Rows { get; } = rows;
    internal ThemeDrawing Boxes { get; } = new(rows);
    internal ThemeTextDrawing Text { get; } = new(rows);
    internal ThemeFillPaint ArcFill { get; } = new(rows);
    internal ThemeTextLayout DirectText { get; } = new();
    internal ThemeIconDrawing Icons { get; } = new(rows);
    internal ThemeParagraphDrawing Paragraphs { get; } = new(rows);
}

internal readonly record struct ThemeFrame(ThemeAssets Assets, ThemeFramePaint Paint, CanvasPassSpace Space)
{
    internal Vector4 Units(Rect bounds) => new Vector4(
        bounds.X * Space.Scale.X + Space.Offset.X, bounds.Y * Space.Scale.Y + Space.Offset.Y,
        bounds.Width * Space.Scale.X, bounds.Height * Space.Scale.Y) / Assets.DrawingFactor;
}
