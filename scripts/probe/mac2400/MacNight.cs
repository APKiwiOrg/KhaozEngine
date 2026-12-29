using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Game;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Windowing;

// mac-night close|modes|launch|pace [box|bare] [once] [auto] [from=windowed|borderless|exclusive] [mode=borderless|exclusive]
// Exit 0 clean, 3 the close threw, 4 the running game threw, 5 a check failed, 9 stalled.
[StructLayout(LayoutKind.Sequential)]
struct Counts { public uint Acquired, Refused, Presented, Dropped, OutstandingAtClose, AfterClose; public double LongestAfterClose, LongestAcquire; }

[StructLayout(LayoutKind.Sequential)]
struct Cocoa
{
    public double X, Y, Width, Height, Scale, LayerWidth, LayerHeight, ScreenWidth, ScreenHeight, Notch, MenuAndDock;
    public uint Visible, Key, Active, Miniaturized, Fullscreen, OnSpace, Occluded, Titled, Sync, WindowId;
    public int Level, ModeWidth, ModeHeight, ModePixels, ModeHz;
}

static class Night
{
    const string Helper = "libnight.dylib";
    [DllImport(Helper)] internal static extern void night_install([MarshalAs(UnmanagedType.I1)] bool handlers);
    [DllImport(Helper)] internal static extern void night_phase(string name);
    [DllImport(Helper)] internal static extern void night_closing();
    [DllImport(Helper)] internal static extern void night_read_counts(out Counts counts);
    [DllImport(Helper)] internal static extern nint night_refusals();
    [DllImport(Helper)] internal static extern nint night_slow();
    [DllImport(Helper)] internal static extern void night_hold(double milliseconds);
    [DllImport(Helper)] internal static extern void night_keep_visible();
    [DllImport(Helper)] internal static extern nint night_above(nint window);
    [DllImport(Helper)] internal static extern void night_wait(double seconds);
    [DllImport(Helper)] internal static extern void night_read_window(nint window, out Cocoa state);
    [DllImport(Helper)] internal static extern void night_toggle(nint window);
    [DllImport(Helper)] internal static extern void night_watch_entry(nint window, [MarshalAs(UnmanagedType.I1)] bool likeADisplay);
    [DllImport(Helper)] internal static extern uint night_entry(out double milliseconds);
    [DllImport(Helper)] internal static extern nint night_frames(nint window);
    [DllImport(Helper)] internal static extern void night_notify(nint window, string name);
    [DllImport(Helper)] internal static extern int night_switch_display([MarshalAs(UnmanagedType.I1)] bool other);
    [DllImport(Helper)] internal static extern void night_press_close(nint window);
    [DllImport(Helper)] internal static extern void night_cover(nint window, [MarshalAs(UnmanagedType.I1)] bool on);
    [DllImport(Helper)] internal static extern void night_zoom(nint window);
    [DllImport(Helper)] internal static extern void night_miniaturize(nint window, [MarshalAs(UnmanagedType.I1)] bool down);
    internal static string Text(nint text) => Marshal.PtrToStringUTF8(text) ?? "";
}

readonly record struct Wait(string Name, Func<bool> Done, double Seconds);

static class MacNight
{
    internal static int Pauses, Bad;
    internal static double? Hold;
    static double _firstPause, _lastPause;
    static readonly Stopwatch Closing = new();

    internal static void Watch(AppWindow window, bool once) => window.CloseRetry = new GpuCloseRetry
    {
        LimitMilliseconds = once ? 0 : 2000,
        Pause = ms =>
        {
            if (Pauses++ == 0) _firstPause = Closing.Elapsed.TotalMilliseconds;
            Thread.Sleep(ms);
            _lastPause = Closing.Elapsed.TotalMilliseconds;
        },
    };

    internal static string[] Args { get; private set; } = [];

    static int Main(string[] args)
    {
        Args = args;
        Hold = args.FirstOrDefault(a => a.StartsWith("hold=")) is { } hold ? double.Parse(hold[5..]) : null;
        using var stalled = new Timer(_ => { Console.WriteLine("STALLED"); Environment.Exit(9); }, null, 80_000, Timeout.Infinite);
        Night.night_install(!args.Contains("plain"));
        bool once = args.Contains("once"), threw = false;
        var options = GameAppOptions.For("KhaozEngine night check", 960, 600);
        options.ClearColor = new Color(0.05f, 0.06f, 0.07f, 1f);
        if (!args.Contains("default")) options.BackgroundThrottle = BackgroundThrottlePolicy.Disabled;
        options.FrameCap = args.Contains("cap60") ? FrameCap.Hz(60) : FrameCap.Auto;
        options.RendererInitializesSwapchain = true;
        if (args.Contains("quiet")) options.FocusOnLaunch = false;
        if (args.Contains("boot=borderless")) options.WindowMode = WindowMode.BorderlessFullscreen;
        if (args.Contains("boot=exclusive")) options.WindowMode = WindowMode.ExclusiveFullscreen;
        if (args.Contains("control")) KhaozEngine.Gpu.GpuBackendProviders.Register(KhaozEngine.Gpu.GpuBackendKind.MetalNative, KhaozEngine.Gpu.Metal.KhaozEngineMetal.CreateControl());
        IDisposable owner;
        AppWindow window;
        Action run;
        if (args.Contains("bare"))
        {
            window = AppWindow.Scaled("KhaozEngine night check", 960, 600);
            int frame = 0;
            (owner, run) = (window, () => window.Run(_ =>
            {
                if (++frame == 90 && Hold is { } late) Night.night_hold(late);
                if (frame == 91) window.Close();
            }));
        }
        else
        {
            var game = new NightGame(options, args);
            (owner, window, run) = (game, game.Handle, game.Run);
        }
        Watch(window, once);
        try { run(); }
        catch (Exception fault)
        {
            threw = true;
            Console.WriteLine($"RUN threw {fault.GetType().Name} reason={fault.GetType().GetProperty("Reason")?.GetValue(fault)} {fault.Message.Split('\n')[0]}");
        }
        if (args.Contains("nohide")) Night.night_keep_visible();
        Night.night_phase("close");
        Night.night_closing();
        Closing.Start();
        string outcome = "clean";
        try { owner.Dispose(); }
        catch (Exception refusal)
        {
            outcome = $"threw {refusal.GetType().Name} reason={refusal.GetType().GetProperty("Reason")?.GetValue(refusal)}";
        }
        double took = Closing.Elapsed.TotalMilliseconds;
        Night.night_wait(0.25); // Late callbacks of the last frames.
        Night.night_read_counts(out var c);
        Console.WriteLine($"CLOSE {outcome} attempts={Pauses + 1} first={_firstPause:0.0} last={_lastPause:0.0} ms={took:0.0}");
        Console.WriteLine($"DRAWABLES acquired={c.Acquired} refused={c.Refused} [{Night.Text(Night.night_refusals()).Trim()}] shown={c.Presented} never_on_screen={c.Dropped} " +
            $"outstanding_at_close={c.OutstandingAtClose} finished_after_close={c.AfterClose} latest={c.LongestAfterClose:0.0} longest_acquire={c.LongestAcquire:0.0} slow=[{Night.Text(Night.night_slow()).Trim()}]");
        return outcome != "clean" ? 3 : threw ? 4 : Bad > 0 ? 5 : 0;
    }
}

sealed partial class NightGame : GameApp3D
{
    readonly string[] _args;
    readonly bool _box;
    readonly IEnumerator<Wait> _script;
    readonly Stopwatch _step = new(), _life = Stopwatch.StartNew();
    MeshHandle _mesh;
    Wait _wait;
    double _call;
    int _frame, _steady;
    bool _started;

    internal AppWindow Handle => Window;
    nint Cocoa => Window.PresentationHandle.Handle;
    bool Sdl => (Environment.GetEnvironmentVariable("KE_WINDOW_PROVIDER") ?? "native") != "silk";

    internal NightGame(in GameAppOptions options, string[] args) : base(options)
    {
        (_args, _box) = (args, !args.Contains("empty"));
        _script = args[0] switch { "modes" => Modes(), "launch" => Launch(), "pace" => Pace(), "edges" => Edges(), "quit" => QuitFrom(), _ => Play() };
    }

    string Arg(string name, string fallback) => _args.FirstOrDefault(a => a.StartsWith(name + "="))?[(name.Length + 1)..] ?? fallback;

    static WindowMode Named(string name) => name switch
    {
        "borderless" => WindowMode.BorderlessFullscreen, "exclusive" => WindowMode.ExclusiveFullscreen, _ => WindowMode.Windowed,
    };

    protected override void OnLoad()
    {
        if (_box) _mesh = Scene.LoadMesh(MeshPrimitives.Box(1.6f));
        if (_args[0] == "launch") Restore();
    }

    protected override void OnDraw3D(Scene3D scene)
    {
        if (_box) scene.Draw(_mesh, Matrix4x4.CreateRotationY(_frame * .05f), new Color(.9f, .6f, .1f));
    }

    protected override void OnUpdate(float dt)
    {
        ++_frame;
        Tick();
        if (_counting) _gameTime += dt;
        if (_started && !Finished()) return;
        _started = true;
        if (_script.MoveNext())
        {
            _wait = _script.Current;
            _steady = 0;
        }
        else Quit();
    }

    bool Finished()
    {
        _steady = _wait.Done() ? _steady + 1 : 0;
        double seconds = _step.Elapsed.TotalSeconds;
        if (_steady < 12 && seconds < _wait.Seconds) return false;
        if (_wait.Name.Length == 0) return true;
        if (_steady == 0) ++MacNight.Bad;
        Console.WriteLine($"{(_steady > 0 ? "ok " : "BAD")} {_wait.Name,-28} call={_call,6:0} ms settled={seconds * 1000,6:0} ms {Describe()}");
        return true;
    }

    // Runs the action as one step. The next frames wait until the window shows what was asked for.
    Wait Do(string name, Action action, Func<bool> done, double seconds = 5)
    {
        Night.night_phase(name.Replace(' ', '-'));
        _step.Restart();
        try { action(); }
        catch (Exception fault)
        {
            ++MacNight.Bad;
            Console.WriteLine($"BAD {name} threw {fault.GetType().Name} {fault.GetType().GetProperty("Reason")?.GetValue(fault)} {fault.Message.Split('\n')[0]}");
        }
        _call = _step.Elapsed.TotalMilliseconds;
        return new(name, done, seconds);
    }

    Wait Rest(double seconds) { _step.Restart(); return new("", () => false, seconds); }

    Cocoa Look() { Night.night_read_window(Cocoa, out var state); return state; }

    // The window, its framebuffer and the layer Core Animation shows agree with Cocoa.
    bool Fits()
    {
        var c = Look();
        return Window.WindowWidth == c.Width && Window.WindowHeight == c.Height && Window.WindowX == c.X && Window.WindowY == c.Y &&
            Window.FramebufferWidth == c.Width * c.Scale && Window.FramebufferHeight == c.Height * c.Scale &&
            c.LayerWidth == Window.FramebufferWidth && c.LayerHeight == Window.FramebufferHeight;
    }

    bool At((int X, int Y, int W, int H) place) => Fits() && Window.WindowMode == WindowMode.Windowed &&
        (Window.WindowX, Window.WindowY, Window.WindowWidth, Window.WindowHeight) == place;

    // Silk covers the work area in borderless, SDL the display. macOS keeps full screen below the notch.
    bool Covers(WindowMode mode)
    {
        var c = Look();
        if (Window.WindowMode != mode || !Fits() || c.Width != c.ScreenWidth || c.Occluded != 0) return false;
        if (mode == WindowMode.BorderlessFullscreen) return Sdl ? c.Height == c.ScreenHeight : c.Height >= c.ScreenHeight - c.MenuAndDock - 1;
        return c.Height >= c.ScreenHeight - c.Notch - 1;
    }

    string Describe()
    {
        var c = Look();
        return $"{Window.WindowMode}/{Window.HostState.State} window={Window.WindowX},{Window.WindowY} {Window.WindowWidth}x{Window.WindowHeight} " +
            $"cocoa={c.X},{c.Y} {c.Width}x{c.Height} pixels={Window.FramebufferWidth}x{Window.FramebufferHeight} layer={c.LayerWidth}x{c.LayerHeight} " +
            $"level={c.Level} key={c.Key} active={c.Active} space={c.Fullscreen} here={c.OnSpace} hidden={c.Occluded} sync={c.Sync} " +
            $"display={c.ModeWidth}x{c.ModeHeight}/{c.ModePixels}@{c.ModeHz}";
    }
}
