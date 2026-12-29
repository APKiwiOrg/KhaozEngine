using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using KhaozEngine.Game;
using KhaozEngine.Windowing;

sealed partial class NightGame
{
    static readonly (int X, int Y, int W, int H) Home = (240, 160, 960, 600);

    static string Entry() { uint asked = Night.night_entry(out double took); return $" entry={took:0} ms requests_in_entry={asked}"; }

    void PutHome() { Window.Resize(Home.W, Home.H); Window.MoveTo(Home.X, Home.Y); }

    // close: some frames in the asked mode, then out.
    IEnumerator<Wait> Play()
    {
        var mode = Named(Arg("from", "windowed"));
        if (mode != WindowMode.Windowed)
            yield return Do("enter " + mode, () => Window.WindowMode = mode, () => Covers(mode));
        _step.Restart();
        Night.night_phase("run");
        int first = _frame;
        yield return new("", () => _frame - first >= 90, 10);
        // The last frame before the close stays on the GPU until some time after the close began.
        if (MacNight.Hold is not { } late) yield break;
        Night.night_hold(late);
        int held = _frame;
        yield return new("", () => _frame > held, 5);
    }

    // Exclusive fullscreen can switch the display to another mode.
    bool Exclusive => !MacNight.Args.Contains("noexclusive");

    // Everything one player does with one window. The place is checked after every return.
    IEnumerator<Wait> Modes()
    {
        yield return Do("open", () => { }, () => Fits() && Look().Visible != 0);
        yield return Do("resize and move", PutHome, () => At(Home));
        yield return Do("resize smaller", () => Window.Resize(701, 433), () => At((Home.X, Home.Y, 701, 433)));
        yield return Do("resize back", PutHome, () => At(Home));

        yield return Do("borderless", () => Window.WindowMode = WindowMode.BorderlessFullscreen, () => Covers(WindowMode.BorderlessFullscreen));
        Console.WriteLine($"    above it: {Night.Text(Night.night_above(Cocoa))}");
        yield return Do("windowed again", () => Window.WindowMode = WindowMode.Windowed, () => At(Home));

        if (Exclusive)
        {
            yield return Do("exclusive", () => Window.WindowMode = WindowMode.ExclusiveFullscreen, () => Covers(WindowMode.ExclusiveFullscreen), 8);
            Console.WriteLine($"    above it: {Night.Text(Night.night_above(Cocoa))}");
            yield return Do("snapshot in exclusive", () => Window.ApplyDisplay(Window.CurrentDisplay with { FrameCapHz = 0 }), () => Covers(WindowMode.ExclusiveFullscreen));
            yield return Do("windowed from exclusive", () => Window.WindowMode = WindowMode.Windowed, () => At(Home), 8);

            yield return Do("exclusive again", () => Window.WindowMode = WindowMode.ExclusiveFullscreen, () => Covers(WindowMode.ExclusiveFullscreen), 8);
            yield return Do("exclusive to borderless", () => Window.WindowMode = WindowMode.BorderlessFullscreen, () => Covers(WindowMode.BorderlessFullscreen), 8);
            yield return Do("borderless to exclusive", () => Window.WindowMode = WindowMode.ExclusiveFullscreen, () => Covers(WindowMode.ExclusiveFullscreen), 8);
            yield return Do("windowed at the end", () => Window.WindowMode = WindowMode.Windowed, () => At(Home), 8);
        }

        // The green button, as the player presses it. Silk keeps saying Windowed.
        yield return Do("green button in", () => Night.night_toggle(Cocoa), () => Look().Fullscreen != 0 && Fits() &&
            Window.WindowMode == (Sdl ? WindowMode.ExclusiveFullscreen : WindowMode.Windowed), 8);
        yield return Do("green button out", () => Night.night_toggle(Cocoa), () => At(Home), 8);

        yield return Do("zoom", () => Night.night_zoom(Cocoa), () => Fits() && Window.WindowWidth > Home.W);
        yield return Do("borderless from zoom", () => Window.WindowMode = WindowMode.BorderlessFullscreen, () => Covers(WindowMode.BorderlessFullscreen));
        yield return Do("windowed from zoom", () => Window.WindowMode = WindowMode.Windowed, () => At(Home));

        yield return Do("minimize", () => Night.night_miniaturize(Cocoa, true), () => Look().Miniaturized != 0);
        yield return Do("ask while minimized", () => { if (Sdl) Window.WindowMode = WindowMode.BorderlessFullscreen; }, () => Look().Miniaturized != 0);
        yield return Do("return", () => Night.night_miniaturize(Cocoa, false), () => Sdl ? Covers(WindowMode.BorderlessFullscreen) : At(Home));
        yield return Do("windowed after return", () => Window.WindowMode = WindowMode.Windowed, () => At(Home));
        Night.night_phase("run");
    }

    // Places and orders a player reaches by hand.
    IEnumerator<Wait> Edges()
    {
        yield return Do("open", () => { }, () => Fits() && Look().Visible != 0);
        foreach (var (name, place) in new[]
        {
            ("work area", (X: 0, Y: 67, W: 2056, H: 1175)), ("almost the work area", (X: 8, Y: 80, W: 2040, H: 1150)),
            ("partly off the screen", (X: 1500, Y: 900, W: 960, H: 600)), ("small", (X: 700, Y: 500, W: 320, H: 200)),
        })
        {
            yield return Do(name, () => { Window.Resize(place.W, place.H); Window.MoveTo(place.X, place.Y); }, () => Fits(), 2);
            var home = (Window.WindowX, Window.WindowY, Window.WindowWidth, Window.WindowHeight);
            foreach (var mode in Exclusive ? new[] { WindowMode.BorderlessFullscreen, WindowMode.ExclusiveFullscreen } : [WindowMode.BorderlessFullscreen])
            {
                yield return Do($"{name} {mode}", () => Window.WindowMode = mode, () => Covers(mode));
                yield return Do($"{name} back", () => Window.WindowMode = WindowMode.Windowed, () => At(home), 3);
            }
        }
        yield return Do("home", PutHome, () => At(Home));
        yield return Do("borderless", () => Window.WindowMode = WindowMode.BorderlessFullscreen, () => Covers(WindowMode.BorderlessFullscreen));
        yield return Do("new bounds meanwhile", () => { Window.Resize(800, 500); Window.MoveTo(100, 120); }, () => Covers(WindowMode.BorderlessFullscreen));
        yield return Do("takes them", () => Window.WindowMode = WindowMode.Windowed, () => At((100, 120, 800, 500)));
        yield return Do("home again", PutHome, () => At(Home));
        yield return Do("ten changes in one frame", () =>
        {
            for (int i = 0; i < 5; i++)
            {
                Window.WindowMode = WindowMode.BorderlessFullscreen;
                Window.WindowMode = WindowMode.Windowed;
            }
        }, () => At(Home));
        if (Exclusive) yield return Do("through all modes at once", () =>
        {
            Window.WindowMode = WindowMode.ExclusiveFullscreen;
            Window.WindowMode = WindowMode.BorderlessFullscreen;
            Window.WindowMode = WindowMode.ExclusiveFullscreen;
            Window.WindowMode = WindowMode.Windowed;
        }, () => At(Home));
        yield return Do("borderless for the button", () => Window.WindowMode = WindowMode.BorderlessFullscreen, () => Covers(WindowMode.BorderlessFullscreen));
        yield return Do("green button in", () => Night.night_toggle(Cocoa), () => Look().Fullscreen != 0 && Fits(), 4);
        yield return Rest(1.2);
        yield return Do("windowed by the game", () => Window.WindowMode = WindowMode.Windowed, () => Look().Fullscreen == 0 && At(Home), 5);
    }

    // The ways out of the game: what=minimized, transition, button.
    IEnumerator<Wait> QuitFrom()
    {
        yield return Do("open", PutHome, () => At(Home));
        Night.night_watch_entry(Cocoa, MacNight.Args.Contains("stuck"));
        switch (Arg("what", "press"))
        {
            case "minimized":
                yield return Do("minimize", () => Night.night_miniaturize(Cocoa, true), () => Look().Miniaturized != 0);
                break;
            case "transition":
                yield return Do("green button in", () => Night.night_toggle(Cocoa), () => true, 1);
                break;
            case "stall":
                // How long the game's loop stands still on the way in and out.
                for (int i = 0; i < 3; i++)
                    foreach (bool enters in new[] { true, false })
                    {
                        _gaps.Clear(); _last = 0; _counting = true;
                        yield return Do(enters ? "green button in" : "green button out", () => Night.night_toggle(Cocoa),
                            () => Look().Fullscreen != 0 == enters && Fits(), 4);
                        int change = _gaps.Count;
                        double changing = _gaps.Sum();
                        yield return Rest(1.5);
                        int middle = _gaps.Count;
                        yield return Rest(1.5);
                        _counting = false;
                        Console.WriteLine($"STALL {(enters ? "in " : "out")} longest={_gaps.Max():0} ms over_50ms={_gaps.Count(gap => gap > 50)} " +
                            $"during the change {change} frames in {changing:0} ms, then {(middle - change) / 1.5:0} fps, then {(_gaps.Count - middle) / 1.5:0} fps, sync={Look().Sync} {Window.HostState.State}");
                    }
                break;
            case "button":
                for (int i = 0; i < int.Parse(Arg("times", "3")); i++)
                    foreach (bool enters in new[] { true, false })
                    {
                        Count();
                        uint before = Acquired();
                        yield return Do(enters ? "button in" : "button out", () => Night.night_toggle(Cocoa),
                            () => Look().Fullscreen != 0 == enters && Fits(), 4);
                        yield return Rest(1.5);
                        _counting = false;
                        uint shown = Acquired();
                        yield return Rest(1);
                        Verdict(enters ? "button in" : "button out", _gaps.Max() < 200 && _gameTime * 1000 > _gaps.Sum() * .95 && Fits() && Acquired() > shown + 20,
                            $"{Loop()} drawables={shown - before} then {Acquired() - shown}/s{(enters ? Entry() : "")}");
                    }
                break;
            case "broken":
                foreach (double after in new[] { .05, .3, .6 })
                {
                    Count();
                    yield return After(() => Night.night_toggle(Cocoa), after);
                    yield return After(() => Night.night_toggle(Cocoa), 4);
                    _counting = false;
                    uint shown = Acquired();
                    yield return Rest(1);
                    Verdict($"broken off at {after:0.00}", _gaps.Max() < 200 && Fits() && Acquired() > shown + 20, $"{Loop()} then {Acquired() - shown}/s space={Look().Fullscreen}{Entry()}");
                    if (Look().Fullscreen != 0) yield return Do("back", () => Night.night_toggle(Cocoa), () => Look().Fullscreen == 0 && Fits(), 5);
                    yield return Rest(1);
                }
                break;
            case "signals":
                foreach (var (name, end, seconds) in new[] { ("no end signal", "", 3.0), ("failed to enter", "NSWindowDidFailToEnterFullScreenNotification", .5) })
                {
                    uint before = Acquired();
                    Count();
                    yield return After(() => Night.night_notify(Cocoa, "NSWindowWillEnterFullScreenNotification"), .4);
                    uint during = Acquired() - before;
                    if (end.Length > 0) Night.night_notify(Cocoa, end);
                    var waited = Stopwatch.StartNew();
                    uint held = Acquired();
                    _step.Restart();
                    yield return new("", () => Acquired() > held + 1, seconds);
                    double back = waited.Elapsed.TotalSeconds + .4;
                    yield return Rest(1);
                    _counting = false;
                    Verdict(name, during <= 3 && back < (end.Length > 0 ? 1 : 2.6) && Acquired() > held + 20, $"{Loop()} drawables meanwhile={during} picture back after {back:0.00} s");
                }
                break;
            case "display":
                Count();
                yield return After(() => Night.night_toggle(Cocoa), .25);
                int switched = Night.night_switch_display(true);
                yield return Rest(4);
                _counting = false;
                uint now = Acquired();
                yield return Rest(1);
                Verdict("display changed", switched == 0 && Fits() && Acquired() > now + 20, $"switch={switched} {Loop()} then {Acquired() - now}/s {Describe()}");
                Night.night_switch_display(false);
                yield return Rest(2);
                now = Acquired();
                yield return Rest(1);
                Verdict("display back", Fits() && Acquired() > now + 20, $"{Acquired() - now}/s {Describe()}");
                break;
            case "settled":
                yield return Do("green button in", () => Night.night_toggle(Cocoa), () => Look().Fullscreen != 0 && Fits(), 4);
                yield return Rest(2);
                foreach (bool other in new[] { true, false })
                {
                    Console.WriteLine($"PLACE before {Night.Text(Night.night_frames(Cocoa))}");
                    Night.night_switch_display(other);
                    yield return Rest(3);
                    Verdict(other ? "display changed in full screen" : "display back in full screen", Fits(), $"{Night.Text(Night.night_frames(Cocoa))} {Describe()}");
                }
                break;
            case "covered":
                foreach (bool on in new[] { false, true, false })
                {
                    Night.night_cover(Cocoa, on);
                    yield return Rest(0.7);
                    Night.night_read_counts(out var before);
                    _gaps.Clear(); _last = 0; _counting = true;
                    var cpu = Process.GetCurrentProcess().TotalProcessorTime;
                    yield return Rest(2);
                    _counting = false;
                    Night.night_read_counts(out var after);
                    double load = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalSeconds / 2;
                    Console.WriteLine($"STALL covered={on} occluded={Look().Occluded} key={Look().Key} fps={_gaps.Count / 2.0:0} drawables={after.Acquired - before.Acquired} cpu={load * 100:0}% longest={_gaps.Max():0} ms");
                }
                break;
            case "leaving":
                yield return Do("green button in", () => Night.night_toggle(Cocoa), () => Look().Fullscreen != 0 && Fits(), 4);
                yield return Rest(1.2);
                yield return Do("green button out", () => Night.night_toggle(Cocoa), () => true, 1);
                break;
            default:
                Night.night_press_close(Cocoa);
                yield return new("closed by the red button", () => false, 2);
                break;
        }
    }

    // A game that starts with a saved full screen, as it hands its snapshot back in OnLoad.
    void Restore()
    {
        var saved = new DisplaySettings(PresentMode.Vsync, 0, Named(Arg("mode", "borderless")), Home.W, Home.H, Home.X, Home.Y);
        Window.ApplyDisplay(saved);
    }

    IEnumerator<Wait> Launch()
    {
        var mode = Named(Arg("mode", "borderless"));
        yield return Do("saved " + mode, () => { }, () => mode == WindowMode.Windowed ? At(Home) : Covers(mode), 8);
        yield return Do("its windowed place", () => Window.WindowMode = WindowMode.Windowed, () => At(Home), 8);
    }

    // How even the frames are on this panel.
    IEnumerator<Wait> Pace()
    {
        yield return Do("open", PutHome, () => At(Home));
        var where = Named(Arg("from", "windowed"));
        if (where != WindowMode.Windowed) yield return Do("enter " + where, () => Window.WindowMode = where, () => Covers(where));
        foreach (var (name, present, cap) in new[]
        {
            ("vsync", PresentMode.Vsync, FrameCap.Auto), ("cap 60", PresentMode.Vsync, FrameCap.Hz(60)),
            ("cap 120", PresentMode.Vsync, FrameCap.Hz(120)), ("cap 144 no vsync", PresentMode.Immediate, FrameCap.Hz(144)),
            ("no vsync", PresentMode.Immediate, FrameCap.Uncapped),
        })
        {
            Window.PresentMode = present;
            Window.FrameCap = cap;
            yield return Rest(0.4);
            _gaps.Clear();
            _last = 0;
            _step.Restart();
            _counting = true;
            yield return new("", () => false, 3);
            _counting = false;
            double[] sorted = [.. _gaps.Order()];
            Console.WriteLine($"PACE {name,-17} fps={1000 / _gaps.Average(),6:0.0} median={sorted[sorted.Length / 2]:0.00} p95={sorted[(int)(sorted.Length * .95)]:0.00} " +
                $"p99={sorted[(int)(sorted.Length * .99)]:0.00} max={sorted[^1]:0.00} frames={sorted.Length} asked={Window.PresentMode} layer_sync={Look().Sync}");
        }
    }

    readonly List<double> _gaps = [];
    long _last;
    bool _counting;
    double _gameTime;

    void Count() { _gaps.Clear(); _last = 0; _gameTime = 0; _counting = true; }

    // Runs the action and waits, without a check of its own.
    Wait After(Action action, double seconds) { _step.Restart(); action(); return new("", () => false, seconds); }

    uint Acquired() { Night.night_read_counts(out var counts); return counts.Acquired; }

    // The longest gap between two frames, and how much of the real time the game got.
    string Loop() => $"longest={_gaps.Max():0} ms over_50ms={_gaps.Count(gap => gap > 50)} frames={_gaps.Count} real={_gaps.Sum():0} ms game={_gameTime * 1000:0} ms";

    void Verdict(string name, bool good, string text)
    {
        if (!good) ++MacNight.Bad;
        Console.WriteLine($"CHECK {(good ? "ok " : "BAD")} {name,-22} {text}");
    }

    void Tick()
    {
        long now = Stopwatch.GetTimestamp();
        if (_counting && _last != 0) _gaps.Add((now - _last) * 1000.0 / Stopwatch.Frequency);
        _last = now;
    }
}
