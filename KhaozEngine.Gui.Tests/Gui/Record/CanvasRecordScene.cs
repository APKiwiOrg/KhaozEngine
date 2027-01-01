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
    private StringBuilder? _output;

    internal CanvasRecordScene(CanvasRecordFixture fixture, int screen, ILogger? log = null, bool development = false)
    {
        var size = screen switch
        {
            1 => (2560u, 1440u),
            2 => (3840u, 2160u),
            3 => (1280u, 720u),
            _ => (1920u, 1080u)
        };
        _target = new(size.Item1, size.Item2);
        _points = new(Width, Height, Width * 2 / 3, Height * 2 / 3);
        _design = new(Width * 4 / 5, Height * 4 / 5);
        _design.Update(Width, Height);
        _rig.CommandList.SetFramebuffer(_target);
        Theme = log is null && !development
            ? WindowTheme.Attach(Batch, fixture.Theme.Library, ThemeFixture.Main)
            : new WindowTheme(Batch, fixture.Theme.Library, ThemeFixture.Main, log, development);
        Theme.BeginFrame(Width, Height, 0);
        Theme.PendingPreparation?.GetAwaiter().GetResult();
        Theme.BeginFrame(Width, Height, 0);
        var names = new CanvasRecordNames(Theme);
        names.Register(NativeCanvas.Token(White.Handle), "fixture:white");
        _record = new(names);
        Batch.CanvasRecorder = rows =>
        {
            if (_output is { } output) _record.Group(output, rows);
        };
        _rig.CommandList.SpriteDraw = () => _output?.Append("sprite-draw\n");
    }

    internal int Width => (int)_target.Width;
    internal int Height => (int)_target.Height;
    internal SpriteBatch Batch => _rig.Batch;
    internal Texture2D White => _rig.White;
    internal WindowTheme Theme { get; }
    internal SpriteFont Font => Theme.Font("text", Case.Pass);
    internal CanvasCase Case { get; private set; } = null!;
    internal int Rows => _record.Rows;
    internal bool RefuseTextureUpload { set => _rig.RefuseTextureUpload = value; }
    internal InputState FrameInput { get; private set; } = default!;

    internal void Record(CanvasCase variant, StringBuilder output, Action<CanvasRecordScene> scene)
    {
        Case = variant;
        _record.BeginCase();
        Theme.SteadyGlow = Case.Steady;
        Theme.ReduceMotion = Case.Reduce;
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
        Prepare(time);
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
            ((IFrameTheme)Theme).Prepare(Width, Height, time, 1, _points.ScaleX, _design.ScaleX);
        else Theme.BeginFrame(Width, Height, time);
    }

    internal void Before(double time, Action draw)
    {
        var output = _output;
        _output = null;
        try { At(time, draw); }
        finally { _output = output; }
    }

    internal InputState Input(Vector2 position, bool down = false, bool edge = false, bool release = false, Key? key = null)
    {
        HashSet<MouseButton> buttons = down ? [MouseButton.Left] : [];
        HashSet<MouseButton> pressed = edge ? [MouseButton.Left] : [];
        HashSet<Key> keys = key is { } typed ? [typed] : [];
        HashSet<MouseButton> released = release ? [MouseButton.Left] : [];
        return new(keys, keys, new HashSet<Key>(), buttons, pressed, position, Vector2.Zero, 0, Width, Height,
            mouseReleased: released);
    }

    public void Dispose()
    {
        Theme.Dispose();
        _target.Dispose();
        _rig.Dispose();
    }
}
