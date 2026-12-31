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

internal sealed class ThemeWindow : IDisposable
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
    private bool _steady, _started, _disposed;

    internal ThemeWindow(SpriteBatch batch, ThemeLibrary library, string name, ILogger? log = null,
        bool development = DevelopmentBuild)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(name);
        if (batch.FrameTheme is not null) throw new InvalidOperationException("The batch already has a theme.");
        if (!GpuRecording.CanOpen(batch.Device)) throw new InvalidOperationException("Create the theme between frames.");

        _batch = batch;
        _library = library;
        _log = log ?? Log.For<ThemeWindow>();
        _development = development;
        var first = PreparedTheme.Read(library, name, 1, development, [], null, keepImages: true);
        Assets = new ThemeAssets(batch.Device, first, development ? ReportNotice : null);
        batch.FrameTheme = this;
    }

    internal ThemeAssets Assets { get; }
    internal float Factor => Assets.DrawingFactor;
    internal double Clock => _clock;
    internal bool Steady => _steady;
    internal ThemePassScales PassScales { get; private set; } = ThemePassScales.Identity;
    internal bool IsDisposed => _disposed;

    internal SpriteFont Font(string style, ThemePass pass = ThemePass.Default) =>
        (_fonts ??= new(this, _batch)).Text(style, pass);

    internal SpriteFont PartFont(string style, ThemePass pass, bool equalFigures = false) =>
        (_fonts ??= new(this, _batch)).Part(style, pass, equalFigures);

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

        _paint?.Boxes.BeginFrame(Assets, milliseconds, steady);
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
        if (batch.FrameTheme is ThemeWindow { _started: true } theme &&
            batch.OpenCanvas(out CanvasPassSpace space) is { } rows)
        {
            if (theme._paint is null)
            {
                theme._paint = new ThemeFramePaint(rows);
                theme._paint.Boxes.BeginFrame(theme.Assets, theme.Clock, theme.Steady);
            }
            frame = new(theme.Assets, theme._paint, space);
            return true;
        }
        frame = default;
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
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
    internal ThemeIconDrawing Icons { get; } = new(rows);
    internal ThemeParagraphDrawing Paragraphs { get; } = new(rows);
}

internal readonly record struct ThemeFrame(ThemeAssets Assets, ThemeFramePaint Paint, CanvasPassSpace Space)
{
    internal Vector4 Units(Rect bounds) => new Vector4(
        bounds.X * Space.Scale.X + Space.Offset.X, bounds.Y * Space.Scale.Y + Space.Offset.Y,
        bounds.Width * Space.Scale.X, bounds.Height * Space.Scale.Y) / Assets.DrawingFactor;
}
