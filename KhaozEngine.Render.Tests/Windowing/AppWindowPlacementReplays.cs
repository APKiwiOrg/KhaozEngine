using System;
using System.Threading.Tasks;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class AppWindowDisposalTests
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
    public Task Native_window_returns_from_fullscreen_to_its_place(string scenario) => Run(scenario);

    internal static void ReplayPlacement(string scenario)
    {
        using var window = CreateWindow("placement replay");
        EnableFullscreenControls();
        AddScaledDisplay(1);
        if (scenario == "place-refused-entry") DeferFullscreenEntry(false);
        FollowWindowManager(WindowManagerReply.Answers);
        window.Show();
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
                Drag(200, 150);
                ReturnsThroughBorderless(window, At(90, 70));
                window.ApplyDisplay(window.CurrentDisplay with { X = 130, Y = 110 });
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30 });
                Drag(200, 150);
                ReturnsThroughBorderless(window, At(130, 110));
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
                AssertBounds(Centred(monitors[1]), window);
                window.ServiceWindow();
                LosePlace();
                // The system moves it to the other display. Assigned again there, the mode shows no place of its own.
                RestoreCompositorBounds(id, monitors[0].X, monitors[0].Y, monitors[0].Width, monitors[0].Height);
                window.ServiceWindow();
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(Centred(monitors[0]), window);
                Drag(monitors[1].X + 60, 40);
                LosePlace();
                Minimized(id, true);
                window.WindowMode = WindowMode.Windowed;
                ReturnsTo(Centred(monitors[1]), window, id);
                LosePlace();
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                window.WindowMode = WindowMode.Windowed;
                AnswerRequests(id);
                AssertBounds(Centred(monitors[1]), window);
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
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }

        // The player moves the window between two turns.
        void Drag(int x, int y)
        {
            RestoreCompositorBounds(id, x, y, 400, 300);
            window.ServiceWindow();
        }

        // Borderless mode comes before the system has put the window back, so nobody has seen its own place.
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
}
