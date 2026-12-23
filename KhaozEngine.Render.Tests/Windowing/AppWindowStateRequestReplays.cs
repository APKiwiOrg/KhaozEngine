using System;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class AppWindowDisposalTests
{
    [NativeTheory]
    [InlineData("state-outside-exit")]
    [InlineData("state-outside-exit-with-request")]
    [InlineData("state-refused-entry")]
    [InlineData("state-maximized-resize")]
    [InlineData("state-maximized-move")]
    [InlineData("state-maximized-apply")]
    [InlineData("state-maximized-apply-changed")]
    [InlineData("state-maximized-wayland")]
    public Task Native_requests_on_a_maximized_or_minimized_window_take_effect(string scenario) => Run(scenario);

    internal static void ReplayStateRequest(string scenario)
    {
        using var window = CreateWindow("state replay",
            kind: scenario == "state-maximized-wayland" ? GpuWindowKind.Wayland : default);
        EnableFullscreenControls();
        AddScaledDisplay(1);
        if (scenario == "state-refused-entry") DeferFullscreenEntry(false);
        FollowWindowManager(WindowManagerReply.Answers);
        window.Show();
        uint id = Window("state replay");
        var windowed = (X: 60, Y: 40, Width: 400, Height: 300);
        window.Resize(windowed.Width, windowed.Height);
        window.MoveTo(windowed.X, windowed.Y);

        switch (scenario)
        {
            case "state-outside-exit":
                Maximize(id);
                var maximized = window.CurrentDisplay;
                Fullscreen(id, true);
                window.ServiceWindow();
                Assert.Equal(WindowMode.ExclusiveFullscreen, window.WindowMode);
                Fullscreen(id, false);
                window.ServiceWindow();
                Assert.Equal(maximized, window.CurrentDisplay);
                ReturnsThroughBorderless(window, windowed);
                break;
            case "state-outside-exit-with-request":
                Maximize(id);
                Fullscreen(id, true);
                window.ServiceWindow();
                window.Resize(500, 350);
                window.MoveTo(200, 150);
                Fullscreen(id, false);
                window.ServiceWindow();
                AssertBounds((200, 150, 500, 350), window);
                break;
            case "state-refused-entry":
                Maximize(id);
                Assert.Throws<NativeWindowException>(() => window.WindowMode = WindowMode.ExclusiveFullscreen);
                Assert.Equal(WindowMode.Windowed, window.WindowMode);
                ReturnsThroughBorderless(window, windowed);
                break;
            case "state-maximized-resize":
                Maximize(id);
                window.Resize(500, 350);
                AssertBounds((windowed.X, windowed.Y, 500, 350), window);
                break;
            case "state-maximized-move":
                Maximize(id);
                window.MoveTo(200, 150);
                AssertBounds((200, 150, windowed.Width, windowed.Height), window);
                break;
            case "state-maximized-apply":
                Maximize(id);
                Focus(0);
                var shown = window.CurrentDisplay;
                window.ApplyDisplay(shown);
                window.EnsureVisible();
                Assert.Equal(shown, window.CurrentDisplay);
                Assert.Equal(0, IsFocused(id));
                break;
            case "state-maximized-apply-changed":
                // One changed value makes the whole snapshot a request, as the Silk host takes it.
                Maximize(id);
                var snapshot = window.CurrentDisplay;
                window.ApplyDisplay(snapshot with { Width = 500, Height = 350 });
                AssertBounds((snapshot.X, snapshot.Y, 500, 350), window);
                Maximize(id);
                window.ApplyDisplay(snapshot with { X = 90, Y = 70 });
                AssertBounds((90, 70, snapshot.Width, snapshot.Height), window);
                break;
            case "state-maximized-wayland":
                Maximize(id);
                var unplaced = window.CurrentDisplay;
                window.MoveTo(200, 150);
                Assert.Equal(unplaced, window.CurrentDisplay);
                window.Resize(500, 350);
                Assert.Equal((500, 350), (window.WindowWidth, window.WindowHeight));
                break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }
    }

    static void ReturnsThroughBorderless(AppWindow window, (int X, int Y, int Width, int Height) windowed)
    {
        window.WindowMode = WindowMode.BorderlessFullscreen;
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(windowed, window);
    }

    static void AssertBounds((int X, int Y, int Width, int Height) expected, AppWindow window) =>
        Assert.Equal(expected, (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight));
}
