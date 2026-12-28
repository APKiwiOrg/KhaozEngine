using System;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class AppWindowReplayTests
{
    [NativeTheory]
    [InlineData("place-dragged")]
    [InlineData("place-maximized")]
    [InlineData("place-set")]
    [InlineData("place-handed-back")]
    [InlineData("place-reverted")]
    [InlineData("place-minimized")]
    [InlineData("place-unknown")]
    [InlineData("place-late")]
    [InlineData("place-refused-entry")]
    [InlineData("place-snapshot-borderless")]
    [InlineData("place-snapshot-exclusive")]
    [InlineData("place-snapshot-system")]
    [InlineData("place-snapshot-launch")]
    [InlineData("place-snapshot-minimized")]
    [InlineData("place-snapshot-display-size")]
    [InlineData("place-snapshot-off-screen")]
    public Task Native_window_returns_from_fullscreen_to_its_place(string scenario) => Run(scenario);

    [NativeFact]
    public Task Native_scaled_window_opens_inside_the_usable_bounds() => Run("scaled-place", usableBounds: "40,60,900,640");
}

public sealed partial class AppWindowDisposalTests
{
    internal static void ReplayPlacement(string scenario)
    {
        using var window = CreateWindow("placement replay",
            kind: scenario is "place-late" or "place-unknown" ? GpuWindowKind.X11 : default);
        EnableFullscreenControls();
        AddScaledDisplay(1);
        if (scenario == "place-refused-entry") DeferFullscreenEntry(false);
        FollowWindowManager(WindowManagerReply.Answers);
        if (scenario != "place-snapshot-launch") window.Show();
        uint id = Window("placement replay");
        var monitors = window.Monitors;
        window.Resize(400, 300);
        Drag(60, 40);

        switch (scenario)
        {
            case "place-dragged":
                ReturnsThroughBorderless(window, At(60, 40));
                Drag(200, 150);
                ReturnsThroughBorderless(window, At(200, 150));
                // The place of an earlier trip is over once the player has moved the window.
                Drag(90, 70);
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(At(90, 70), window);
                ReportExitFirst();
                foreach (bool system in new[] { false, true })
                {
                    ReturnsThroughBorderless(window, At(90, 70));
                    Drag(120, 80);
                    if (system) EnterSystemFullscreen(id);
                    else window.WindowMode = WindowMode.ExclusiveFullscreen;
                    window.ServiceWindow();
                    Assert.Equal(WindowMode.ExclusiveFullscreen, window.WindowMode);
                    window.WindowMode = WindowMode.Windowed;
                    AnswerRequests(id);
                    AssertBounds(At(120, 80), window);
                    window.ServiceWindow();
                    Drag(90, 70);
                }
                Drag(150, 100);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                window.WindowMode = WindowMode.Windowed;
                AnswerRequests(id);
                AssertBounds(At(150, 100), window);
                break;
            case "place-maximized":
                Maximize(id);
                ReturnsThroughBorderless(window, At(60, 40));
                Drag(200, 150);
                Maximize(id);
                ReturnsThroughBorderless(window, At(200, 150));
                window.WindowMode = WindowMode.BorderlessFullscreen;
                Maximize(id);
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(At(200, 150), window);
                break;
            case "place-set":
                window.MoveTo(90, 70);
                ReturnsThroughBorderless(window, At(90, 70));
                Drag(200, 150);
                ReturnsThroughBorderless(window, At(200, 150));
                window.ApplyDisplay(window.CurrentDisplay with { X = 130, Y = 110 });
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30 });
                ReturnsThroughBorderless(window, At(130, 110));
                Drag(200, 150);
                ReturnsThroughBorderless(window, At(200, 150));
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.MoveTo(170, 120);
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(At(170, 120), window);
                // The monitor's centre is the one for the windowed size, not for the size that covers it.
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.MoveToMonitor(1);
                AssertCovers(monitors[1], window);
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(Centred(monitors[1]), window);
                ReportExitFirst();
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                window.MoveToMonitor(0);
                window.WindowMode = WindowMode.Windowed;
                AnswerRequests(id);
                AssertBounds(Centred(monitors[0]), window);
                break;
            case "place-handed-back":
                foreach (var handBack in new Action[]
                {
                    () => window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30 }),
                    window.EnsureVisible,
                    () =>
                    {
                        window.ApplyDisplay(window.CurrentDisplay with { WindowMode = WindowMode.BorderlessFullscreen });
                        window.WindowMode = WindowMode.Windowed;
                    },
                })
                {
                    window.MoveTo(170, 120);
                    Drag(200, 150);
                    handBack();
                    ReturnsThroughBorderless(window, At(200, 150));
                    Drag(90, 70);
                    ReturnsThroughBorderless(window, At(90, 70));
                }
                break;
            case "place-reverted":
                var before = window.CurrentDisplay;
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.ApplyDisplay(before with { WindowMode = WindowMode.BorderlessFullscreen });
                window.ApplyDisplay(before);
                AssertBounds(At(60, 40), window);
                Drag(200, 150);
                ReturnsThroughBorderless(window, At(200, 150));
                break;
            case "place-minimized":
                Minimized(id, true);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                ReturnsTo(Covering(monitors[0]), window, id);
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(At(60, 40), window);
                Drag(200, 150);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                Minimized(id, true);
                window.WindowMode = WindowMode.Windowed;
                ReturnsTo(At(200, 150), window, id);
                Drag(90, 70);
                Minimized(id, true);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.WindowMode = WindowMode.Windowed;
                ReturnsTo(At(90, 70), window, id);
                break;
            case "place-unknown":
                ReportExitFirst();
                Drag(monitors[1].X + 60, 40);
                LosePlace();
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(At(monitors[1].X + 60, 40), window);
                window.ServiceWindow();
                LosePlace();
                // The system moves it to the other display, which is not where the player left it.
                RestoreCompositorBounds(id, monitors[0].X, monitors[0].Y, monitors[0].Width, monitors[0].Height);
                window.ServiceWindow();
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(At(monitors[1].X + 60, 40), window);
                Drag(monitors[1].X + 90, 70);
                LosePlace();
                Minimized(id, true);
                window.WindowMode = WindowMode.Windowed;
                ReturnsTo(At(monitors[1].X + 90, 70), window, id);
                LosePlace();
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                window.WindowMode = WindowMode.Windowed;
                AnswerRequests(id);
                AssertBounds(At(monitors[1].X + 90, 70), window);
                break;
            case "place-late":
                window.WindowMode = WindowMode.BorderlessFullscreen;
                HoldBounds(id);
                window.WindowMode = WindowMode.Windowed;
                window.ServiceWindow();
                AssertCovers(monitors[0], window);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                AnswerRequests(id);
                AssertCovers(monitors[0], window);
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(At(60, 40), window);
                break;
            case "place-refused-entry":
                // A maximized window is not restored only to learn its place.
                Maximize(id);
                var maximized = window.CurrentDisplay;
                Assert.Throws<NativeWindowException>(() => window.WindowMode = WindowMode.ExclusiveFullscreen);
                Assert.Equal(maximized, window.CurrentDisplay);
                ReturnsThroughBorderless(window, At(60, 40));
                break;
            case "place-snapshot-borderless":
            case "place-snapshot-exclusive":
                var (mode, other) = scenario == "place-snapshot-borderless"
                    ? (WindowMode.BorderlessFullscreen, WindowMode.ExclusiveFullscreen)
                    : (WindowMode.ExclusiveFullscreen, WindowMode.BorderlessFullscreen);
                foreach (var next in new[] { mode, other, WindowMode.Windowed })
                {
                    window.WindowMode = mode;
                    window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30, WindowMode = next });
                    Assert.Equal(next, window.WindowMode);
                    window.WindowMode = WindowMode.Windowed;
                    AssertBounds(At(60, 40), window);
                    // A size changed in the snapshot is a request, the origin beside it is not.
                    window.WindowMode = mode;
                    window.ApplyDisplay(window.CurrentDisplay with { WindowMode = next, Width = 500, Height = 350 });
                    window.WindowMode = WindowMode.Windowed;
                    AssertBounds((60, 40, 500, 350), window);
                    window.Resize(400, 300);
                }
                // A panel or a camera notch can hold a fullscreen window off its display's edge.
                window.WindowMode = mode;
                RestoreCompositorBounds(id, 0, 32, monitors[0].Width, monitors[0].Height - 32);
                window.ServiceWindow();
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 60 });
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(At(60, 40), window);
                // Asked for directly, the same bounds are a request.
                window.WindowMode = mode;
                window.Resize(monitors[0].Width, monitors[0].Height);
                window.MoveTo(monitors[0].X, monitors[0].Y);
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(Covering(monitors[0]), window);
                break;
            case "place-snapshot-system":
                // The set position is off-screen by now, but the player has the window here.
                window.MoveTo(monitors[1].X + 60, 40);
                Drag(60, 40);
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 60 });
                RemoveDisplay(1);
                Fullscreen(id, true);
                RestoreCompositorBounds(id, monitors[0].X, monitors[0].Y, monitors[0].Width, monitors[0].Height);
                window.ServiceWindow();
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30 });
                window.EnsureVisible();
                Fullscreen(id, false);
                Drag(60, 40);
                AssertBounds(At(60, 40), window);
                break;
            case "place-snapshot-launch":
                foreach (var saved in new[] { WindowMode.BorderlessFullscreen, WindowMode.ExclusiveFullscreen })
                    foreach (var monitor in monitors)
                    {
                        window.ApplyDisplay(new DisplaySettings(PresentMode.Immediate, 0, saved,
                            monitor.Width, monitor.Height, monitor.X, monitor.Y));
                        window.EnsureVisible();
                        Assert.Equal(saved, window.WindowMode);
                        // A hidden window enters exclusive fullscreen when it is shown, on the display that holds it.
                        Assert.Equal(monitor.Index, window.CurrentMonitorIndex);
                        window.WindowMode = WindowMode.Windowed;
                        AssertBounds(At(60, 40), window);
                        // Saved after a size was chosen in a menu, only the display's origin is left of the fullscreen bounds.
                        if (monitor != monitors[0]) continue;
                        window.ApplyDisplay(new DisplaySettings(PresentMode.Immediate, 0, saved, 500, 350, monitor.X, monitor.Y));
                        window.WindowMode = WindowMode.Windowed;
                        AssertBounds((60, 40, 500, 350), window);
                        window.Resize(400, 300);
                    }
                // Saved by the GLFW host while minimized on Windows, far off every display and without a size.
                foreach (var saved in new[] { WindowMode.Windowed, WindowMode.BorderlessFullscreen, WindowMode.ExclusiveFullscreen })
                {
                    window.ApplyDisplay(new DisplaySettings(PresentMode.Immediate, 0, saved, 0, 0, -32000, -32000));
                    window.EnsureVisible();
                    Assert.Equal(saved, window.WindowMode);
                    window.WindowMode = WindowMode.Windowed;
                    AssertBounds(At(60, 40), window);
                }
                var onSecond = new DisplaySettings(PresentMode.Immediate, 0, WindowMode.ExclusiveFullscreen,
                    monitors[1].Width, monitors[1].Height, monitors[1].X, monitors[1].Y);
                // A window in fullscreen stays on its display.
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.ApplyDisplay(onSecond);
                Assert.Equal(0, window.CurrentMonitorIndex);
                window.WindowMode = WindowMode.Windowed;
                // The launch monitor outranks the one of the snapshot, in a mode that cannot move later.
                window.InitialMonitor = InitialMonitor.At(1);
                window.ApplyDisplay(onSecond with { X = monitors[0].X, Y = monitors[0].Y });
                window.Show();
                AssertCovers(monitors[1], window);
                window.ApplyLaunchPlacement();
                AssertCovers(monitors[1], window);
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(Centred(monitors[1]), window);
                break;
            case "place-snapshot-display-size":
                // A menu that offers the display's own size sends it without a position or with the windowed one.
                foreach (var chosen in new[] { WindowMode.BorderlessFullscreen, WindowMode.ExclusiveFullscreen })
                    foreach (bool launch in new[] { false, true })
                        foreach (var (x, y) in new[]
                        {
                            (DisplaySettings.PositionUnspecified, DisplaySettings.PositionUnspecified), (90, 70),
                        })
                        {
                            if (!launch) window.WindowMode = chosen;
                            window.ApplyDisplay(new DisplaySettings(PresentMode.Immediate, 0, chosen,
                                monitors[0].Width, monitors[0].Height, x, y));
                            window.WindowMode = WindowMode.Windowed;
                            AssertBounds((x == 90 ? 90 : 60, x == 90 ? 70 : 40, monitors[0].Width, monitors[0].Height), window);
                            window.Resize(400, 300);
                            window.MoveTo(60, 40);
                        }
                break;
            case "place-snapshot-minimized":
                foreach (var saved in new[] { WindowMode.BorderlessFullscreen, WindowMode.ExclusiveFullscreen })
                {
                    Minimized(id, true);
                    window.ApplyDisplay(new DisplaySettings(PresentMode.Immediate, 0, saved,
                        monitors[1].Width, monitors[1].Height, monitors[1].X, monitors[1].Y));
                    ReturnsTo(Covering(monitors[1]), window, id);
                    window.WindowMode = WindowMode.Windowed;
                    AssertBounds(At(60, 40), window);
                }
                break;
            case "place-snapshot-off-screen":
                // A window as large as the display would still show at the first place, and go elsewhere from the second.
                foreach (var fullscreen in new[] { WindowMode.BorderlessFullscreen, WindowMode.ExclusiveFullscreen })
                    foreach (var (place, expected) in new (Action, (int, int, int, int))[]
                    {
                        (() => { window.MoveTo(-500, 100); window.EnsureVisible(); }, At(0, 100)),
                        (() => window.ApplyDisplay(window.CurrentDisplay with { X = 60, Y = 748, Width = 0, Height = 0 }), At(60, 468)),
                    })
                    {
                        window.MoveTo(60, 40);
                        window.WindowMode = fullscreen;
                        place();
                        window.WindowMode = WindowMode.Windowed;
                        AssertBounds(expected, window);
                    }
                break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }

        // The player moves the window between two turns.
        void Drag(int x, int y)
        {
            Settle(window);
            RestoreCompositorBounds(id, x, y, 400, 300);
            window.ServiceWindow();
        }

        // Borderless mode comes before the system has put the window back, so the window never shows its place there.
        void LosePlace()
        {
            EnterSystemFullscreen(id);
            window.ServiceWindow();
            LeaveSystemFullscreen(id);
            window.ServiceWindow();
            window.WindowMode = WindowMode.BorderlessFullscreen;
            AnswerRequests(id);
            AssertCovers(monitors[1], window);
        }

        static (int X, int Y, int Width, int Height) At(int x, int y) => (x, y, 400, 300);

        static (int X, int Y, int Width, int Height) Centred(MonitorInfo monitor)
        {
            var (x, y) = WindowPlacement.CenterOn(monitor, 400, 300);
            return (x, y, 400, 300);
        }
    }

    internal static void ReplayScaledPlace()
    {
        using var first = CreateWindow("first");
        EnableFullscreenControls();
        var fit = (Fraction: 0.75f, MaxScale: 2f);
        (int X, int Y, int Width, int Height) placedBySdl = (290, 230, 400, 300), centred = (170, 140, 640, 480);

        using (var plain = CreateWindow("plain", width: 400, height: 300)) AssertBounds(placedBySdl, plain);
        using (var tall = CreateWindow("tall", width: 800, height: 600))
        {
            AssertBounds((90, 100, 800, 600), tall);
            tall.InitialMonitor = InitialMonitor.Primary;
            tall.ApplyLaunchPlacement();
            AssertBounds((90, 100, 800, 600), tall);
        }
        using (var wayland = CreateWindow("wayland", kind: GpuWindowKind.Wayland, width: 400, height: 300, fit: fit))
            AssertBounds(placedBySdl with { Width = 640, Height = 480 }, wayland);
        // GameApp asks for its mode before the first turn, while X11 still has time to answer the opening place.
        using (var x11 = CreateWindow("x11", kind: GpuWindowKind.X11, width: 400, height: 300, fit: fit))
        {
            AssertBounds(centred, x11);
            x11.Show();
            ReturnsThroughBorderless(x11, centred);
        }

        using var window = CreateWindow("scaled", width: 400, height: 300, fit: fit);
        AssertBounds(centred, window);
        window.Show();
        ReturnsThroughBorderless(window, centred);
        // The centre holds only until the window system has answered, so a later drag wins.
        RestoreCompositorBounds(Window("scaled"), 200, 150, 640, 480);
        window.ServiceWindow();
        ReturnsThroughBorderless(window, (200, 150, 640, 480));
        window.MoveTo(90, 70);
        ReturnsThroughBorderless(window, (90, 70, 640, 480));

        // Larger than the usable bounds, a window keeps its left edge and its title bar inside them.
        using var large = CreateWindow("large", width: 950, height: 700, fit: fit);
        AssertBounds((40, 100, 950, 700), large);
    }
}
