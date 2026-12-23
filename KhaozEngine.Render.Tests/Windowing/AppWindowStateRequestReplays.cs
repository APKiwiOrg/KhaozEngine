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
    [InlineData("state-outside-exit")]
    [InlineData("state-outside-exit-with-request")]
    [InlineData("state-refused-entry")]
    public Task Native_requests_on_a_maximized_or_minimized_window_take_effect(string scenario) => Run(scenario);

    internal static void ReplayStateRequest(string scenario)
    {
        using var window = CreateWindow("state replay");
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
