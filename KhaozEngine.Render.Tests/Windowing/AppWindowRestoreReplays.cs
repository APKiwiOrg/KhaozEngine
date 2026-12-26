using System;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class AppWindowReplayTests
{
    [NativeTheory]
    [InlineData("restore-monitor")]
    [InlineData("restore-borderless")]
    [InlineData("restore-unanswered")]
    [InlineData("restore-minimize")]
    [InlineData("restore-activation")]
    [InlineData("restore-ignored-minimize")]
    [InlineData("restore-returns-maximized")]
    [InlineData("restore-wayland")]
    public Task Native_restore_settles_before_the_window_takes_its_place(string scenario) => Run(scenario);
}

public sealed partial class AppWindowDisposalTests
{
    internal static unsafe void ReplayRestore(string scenario)
    {
        using var window = CreateWindow("restore replay",
            kind: scenario == "restore-wayland" ? GpuWindowKind.Wayland : default);
        EnableFullscreenControls();
        AddScaledDisplay(1);
        FollowWindowManager(scenario switch
        {
            "restore-unanswered" => WindowManagerReply.AnswersLate,
            "restore-ignored-minimize" => WindowManagerReply.IgnoresMinimize,
            "restore-returns-maximized" => WindowManagerReply.ReturnsMaximized,
            _ => WindowManagerReply.Answers,
        });
        window.Show();
        uint id = Window("restore replay");
        var token = (khaoz_platform_window*)window.NativeWindowForTests;
        khaoz_platform_result result;
        var monitors = window.Monitors;
        window.Resize(400, 300);
        window.MoveTo(60, 40);

        switch (scenario)
        {
            case "restore-monitor":
                Maximize(id);
                window.MoveToMonitor(1);
                AnswerRequests(id);
                Assert.Equal((400, 300), (window.WindowWidth, window.WindowHeight));
                Assert.Equal(WindowPlacement.CenterOn(monitors[1], 400, 300), (window.WindowX, window.WindowY));
                break;
            case "restore-borderless":
                Maximize(id);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                AnswerRequests(id);
                AssertCovers(monitors[0], window);
                break;
            case "restore-unanswered":
                Maximize(id);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                AnswerRequests(id);
                Assert.Equal((monitors[0].Width, monitors[0].Height), (window.WindowWidth, window.WindowHeight));
                break;
            case "restore-minimize":
                Assert.Equal(0, KhaozNative.khaoz_platform_window_minimize(token, &result));
                Assert.Equal(0, KhaozNative.khaoz_platform_window_restore(token, &result));
                AnswerRequests(id);
                Assert.Equal(HostWindowState.Normal, window.HostState.State);
                break;
            case "restore-activation":
                // A minimize that has been and gone leaves nothing to restore.
                Assert.Equal(0, KhaozNative.khaoz_platform_window_minimize(token, &result));
                AnswerRequests(id);
                Assert.Equal(0, KhaozNative.khaoz_platform_pump(&result));
                Minimized(id, false);
                Focus(0);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.MoveToMonitor(1);
                window.WindowMode = WindowMode.Windowed;
                Assert.Equal(0, IsFocused(id));
                Maximize(id);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                Assert.Equal(1, IsFocused(id));
                break;
            case "restore-ignored-minimize":
                Assert.Equal(0, KhaozNative.khaoz_platform_window_minimize(token, &result));
                Focus(0);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                Assert.Equal(0, IsFocused(id));
                break;
            case "restore-returns-maximized":
                Maximize(id);
                var before = window.CurrentDisplay;
                Minimized(id, true);
                window.ServiceWindow();
                window.RequestForeground();
                AnswerRequests(id);
                Assert.Equal(before, window.CurrentDisplay);
                break;
            case "restore-wayland":
                Maximize(id);
                var maximized = window.CurrentDisplay;
                window.MoveToMonitor(1);
                AnswerRequests(id);
                Assert.Equal(maximized, window.CurrentDisplay);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                Maximize(id);
                window.MoveToMonitor(1);
                AnswerRequests(id);
                Assert.Equal((monitors[1].Width, monitors[1].Height), (window.WindowWidth, window.WindowHeight));
                break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }
    }
}
