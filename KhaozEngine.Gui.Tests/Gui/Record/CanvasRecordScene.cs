using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using KhaozEngine.App;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Windowing;

namespace KhaozEngine.Tests.Gui;

internal sealed record CanvasCase(string Name, int Screen, WidgetState State, int Content = 0,
    bool Focus = false, int Turn = 0, bool Steady = false, bool Reduce = false, bool Motion = false, int Time = 240,
    ThemePass Pass = ThemePass.Default)
{
    internal bool Expanded => Pass != ThemePass.Default;
    internal Rect Box => Content switch
    {
        4 => new(31.25f, 42.5f, 63, 47),
        5 => new(31.25f, 42.5f, 98, 47),
        _ => new(31.25f, 42.5f, 184, 52),
    };
    internal float Opacity => Content == 3 ? .5f : 1;
    internal float TextScale => Content == 3 ? .875f : 1;
    internal bool Icon => Content is 1 or 3 or 4 or 5;
    internal bool Enabled => State != WidgetState.Disabled;
    internal bool Selected => State is WidgetState.Selected or WidgetState.SelectedHover;
    internal LocalizedText Text => LocalizedText.Raw(Content switch
    {
        1 or 5 => "Wide words roll over a narrow margin",
        2 => "",
        _ => "Find gear",
    });
}

internal sealed class CanvasRecordScene : IDisposable
{
    private readonly TreeViewDrawRig _rig = new();
    private readonly TreeViewDrawRig.Framebuffer _target;
    private readonly CanvasRowRecord _record;
    private readonly UiViewport _points;
    private readonly DesignViewport _design;
    private readonly StringBuilder _uploads = new();
    private readonly string _firstUploads = "";
    private readonly WindowTheme? _theme;
    private StringBuilder? _output;

    internal CanvasRecordScene(CanvasRecordFixture fixture, int screen, ILogger? log = null, bool development = false,
        string? theme = ThemeFixture.Main)
    {
        var size = screen switch
        {
            1 => (2560u, 1440u),
            2 => (3840u, 2160u),
            3 => (1280u, 720u),
            4 => (1499u, 900u),
            5 => (1500u, 899u),
            6 => (1500u, 900u),
            7 => (2400u, 1215u),
            _ => (1920u, 1080u)
        };
        _target = new(size.Item1, size.Item2);
        _points = new(Width, Height, Width * 2 / 3, Height * 2 / 3);
        _design = new(Width * 4 / 5, Height * 4 / 5);
        _design.Update(Width, Height);
        _rig.CommandList.SetFramebuffer(_target);
        if (theme is null)
        {
            var plain = new CanvasRecordNames(null);
            plain.Register(NativeCanvas.Token(White.Handle), "fixture:white");
            plain.Register(NativeCanvas.Token(Gear.Handle), "fixture:gear");
            plain.Register(NativeCanvas.Token(_rig.Font.Atlas.Handle), "fixture:font");
            _record = new(plain);
            _rig.CommandList.SpriteDraw = call =>
            {
                if (_output is { } output) SpriteRecord.Draw(output, plain, call, places: !SystemCurves || !call.Textures.Resources.Contains(White.Handle));
            };
            return;
        }
        _rig.TextureUpload = (texture, region, data) => SpriteRecord.Upload(_uploads, texture, region, data);
        _theme = log is null && !development
            ? WindowTheme.Attach(Batch, fixture.Theme.Library, theme)
            : new WindowTheme(Batch, fixture.Theme.Library, theme, log, development);
        Theme.BeginFrame(Width, Height, 0);
        Theme.PendingPreparation?.GetAwaiter().GetResult();
        Theme.BeginFrame(Width, Height, 0);
        var names = new CanvasRecordNames(Theme);
        names.Register(NativeCanvas.Token(White.Handle), "fixture:white");
        names.Register(NativeCanvas.Token(Gear.Handle), "fixture:gear");
        _firstUploads = _uploads.ToString();
        _record = new(names, shortForm: theme != ThemeFixture.Main);
        Batch.CanvasRecorder = rows =>
        {
            if (_output is { } output) _record.Group(output, rows);
        };
        _rig.CommandList.SpriteDraw = call =>
        {
            if (_output is { } output) SpriteRecord.Draw(output, names, call);
        };
    }

    internal int Width => (int)_target.Width;
    internal int Height => (int)_target.Height;
    internal SpriteBatch Batch => _rig.Batch;
    internal Texture2D White => _rig.White;
    internal Texture2D Gear => field ??= _rig.Picture(24, 16);
    internal string Uploads => _firstUploads;
    internal WindowTheme Theme => _theme!;
    internal SpriteFont Font => _theme?.Font("text", Case.Pass) ?? _rig.Font;
    internal SpriteFont FontOf(string style) => _theme?.Font(style) ?? _rig.Font;
    internal SpriteFont PartFontOf(string style) => _theme?.PartFont(style, ThemePass.Default) ?? _rig.Font;
    internal CanvasCase Case { get; private set; } = null!;
    internal int Rows => _record.Rows;
    internal int FrameLimit { private get; set; } = int.MaxValue;
    /// <summary>The plain sprites follow curves that each system rounds in its own way.</summary>
    internal bool SystemCurves { private get; set; }
    internal bool RefuseTextureUpload { set => _rig.RefuseTextureUpload = value; }
    internal InputState FrameInput { get; private set; } = default!;

    internal void Record(CanvasCase variant, StringBuilder output, Action<CanvasRecordScene> scene)
    {
        Case = variant;
        _record.BeginCase();
        if (_theme is not null)
        {
            _theme.SteadyGlow = Case.Steady;
            _theme.ReduceMotion = Case.Reduce;
        }
        Prepare(0);
        output.Append("case=").Append(Case.Name).Append("\tscreen=").Append(Width).Append('x').Append(Height).Append('\n');
        _output = output;
        try { scene(this); }
        finally { _output = null; }
    }

    internal void Draw(Action paint, Action<Pointer>? update = null, Rect? hit = null)
    {
        var pointer = new Pointer();
        Rect area = hit ?? Case.Box;
        Vector2 centre = new(area.X + area.Width / 2, area.Y + area.Height / 2);
        bool hover = Case.State is WidgetState.Hover or WidgetState.Pressed or WidgetState.SelectedHover || Case.Turn != 0;
        bool press = Case.State == WidgetState.Pressed;
        var output = _output;
        _output = null;
        try
        {
            Frame(0, false, false, false);
            if (hover) Frame(100, true, false, false);
            if (press) Frame(160, true, true, true);
            if (Case.Turn < 0) Frame(125, false, false, false);
        }
        finally { _output = output; }
        Frame(Case.Turn == 0 ? Case.Time : Case.Turn > 0 ? 125 : 155, hover && Case.Turn >= 0, press, false);

        void Frame(double time, bool inside, bool down, bool edge)
        {
            At(time, () =>
            {
                var position = inside ? centre : new Vector2(-10);
                FrameInput = Input(position, down, edge);
                pointer.Update(FrameInput);
                update?.Invoke(pointer);
                paint();
            });
        }
    }

    internal void At(double time, Action draw)
    {
        if (FrameLimit-- <= 0) _output = null;
        Prepare(time);
        _rig.CommandList.Begin();
        Batch.NewFrame(_rig.CommandList, Width, Height);
        if (Case.Pass is ThemePass.Points or ThemePass.Design)
        {
            IDesignViewport viewport = Case.Pass == ThemePass.Points ? _points : _design;
            var offset = Matrix4x4.CreateTranslation(10.25f / viewport.ScaleX, 6.5f / viewport.ScaleY, 0);
            Batch.Begin(viewport, offset, SamplerMode.Linear);
        }
        else Batch.Begin(SamplerMode.Linear);
        draw();
        Batch.End();
    }

    private void Prepare(double time)
    {
        if (Case.Expanded)
            ((IFrameTheme?)_theme)?.Prepare(Width, Height, time, 1, _points.ScaleX, _design.ScaleX);
        else _theme?.BeginFrame(Width, Height, time);
    }

    /// <summary>One frame through a viewport of the case, such as one that stretches or starts outside the target.</summary>
    internal void Through(IDesignViewport viewport, double time, Action draw, float unit = 1)
    {
        if (FrameLimit-- <= 0) _output = null;
        ((IFrameTheme?)_theme)?.Prepare(Width, Height, time, unit, viewport.ScaleX, viewport.ScaleX);
        _rig.CommandList.Begin();
        Batch.NewFrame(_rig.CommandList, Width, Height);
        Batch.Begin(viewport, SamplerMode.Point);
        draw();
        Batch.End();
    }

    /// <summary>Gives the theme another size and waits until its pictures have it too.</summary>
    internal void Resize(float playerSize, double time)
    {
        Theme.PlayerSize = playerSize;
        Before(time, () => { });
        Theme.PendingPreparation?.GetAwaiter().GetResult();
        Before(time, () => { });
    }

    /// <summary>Writes a value that a call gave back beside the rows that it made.</summary>
    internal void Note(string name, string value) => _output?.Append(name).Append('=').Append(value).Append('\n');

    internal void Note(string name, Rect value) => Note(name, RecordBits.Four(new(value.X, value.Y, value.Width, value.Height)));

    internal void Before(double time, Action draw)
    {
        var output = _output;
        _output = null;
        try { At(time, draw); }
        finally { _output = output; }
    }

    internal InputState Input(Vector2 position, bool down = false, bool edge = false, bool release = false, Key? key = null, float scroll = 0)
    {
        HashSet<MouseButton> buttons = down ? [MouseButton.Left] : [];
        HashSet<MouseButton> pressed = edge ? [MouseButton.Left] : [];
        HashSet<Key> keys = key is { } typed ? [typed] : [];
        HashSet<MouseButton> released = release ? [MouseButton.Left] : [];
        return new(keys, keys, new HashSet<Key>(), buttons, pressed, position, Vector2.Zero, scroll, Width, Height,
            mouseReleased: released);
    }

    public void Dispose()
    {
        _theme?.Dispose();
        _target.Dispose();
        _rig.Dispose();
    }
}
