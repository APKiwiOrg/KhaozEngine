using System;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class AppWindowDisposalTests
{
    internal static void ReplayRollbackEnter()
    {
        using var window = CreateWindow("rollback enter");
        EnableFullscreenControls();
        Assert.Equal(1, SetDeferredFullscreenEntry(FullscreenReply.EnterDuringResize));
        window.WindowMode = WindowMode.ExclusiveFullscreen;
        window.Resize(103, 79);
        window.MoveTo(43, 59);
        Assert.Throws<NativeWindowException>(window.Show);
        Assert.Equal(WindowMode.ExclusiveFullscreen, window.CurrentDisplay.WindowMode);
        uint id = Window("rollback enter");
        Fullscreen(id, false);
        RestoreCompositorBounds(id, 57, 73, 117, 83);
        window.Run(_ =>
        {
            Assert.Equal(WindowMode.Windowed, window.WindowMode);
            Assert.Equal((43, 59, 103, 79), (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight));
            window.Close();
        });
    }

    internal static void ReplayCancelledRequest(bool entering, bool confirmed)
    {
        using var window = CreateWindow("cancelled request");
        EnableFullscreenControls();
        window.Show();
        var requested = entering ? WindowMode.ExclusiveFullscreen : WindowMode.Windowed;
        var held = entering ? WindowMode.Windowed : WindowMode.ExclusiveFullscreen;
        if (!entering)
        {
            DeferFullscreenEntry(true);
            window.WindowMode = WindowMode.ExclusiveFullscreen;
        }
        var reply = (entering, confirmed) switch
        {
            (true, true) => FullscreenReply.Timeout,
            (true, false) => FullscreenReply.StallEntry,
            (false, true) => FullscreenReply.TimeoutExit,
            (false, false) => FullscreenReply.StallExit,
        };
        Assert.Equal(1, SetDeferredFullscreenEntry(reply));
        Assert.Throws<NativeWindowException>(() => window.WindowMode = requested);
        window.WindowMode = held;
        Assert.Equal(held, window.CurrentDisplay.WindowMode);
        DeferFullscreenEntry(true);
        uint id = Window("cancelled request");
        Fullscreen(id, entering);
        bool lateCompletion = !confirmed;
        window.Run(_ =>
        {
            if (lateCompletion)
            {
                Assert.Equal(held, window.CurrentDisplay.WindowMode);
                Fullscreen(id, entering);
                lateCompletion = false;
                return;
            }
            Assert.Equal(requested, window.WindowMode);
            window.Close();
        });
    }

    internal static void ReplayRefusedFullscreenRepeat()
    {
        const string title = "refused fullscreen repeat";
        using var window = CreateWindow(title);
        EnableFullscreenControls();
        window.Show();
        Assert.Equal(1, SetDeferredFullscreenEntry(FullscreenReply.StallEntry));
        Assert.Throws<NativeWindowException>(() => window.WindowMode = WindowMode.ExclusiveFullscreen);

        Assert.Equal(1, SetDeferredFullscreenEntry(FullscreenReply.RefuseBeforeSync));
        var refusal = Assert.Throws<NativeWindowException>(() => window.WindowMode = WindowMode.ExclusiveFullscreen);
        Assert.Equal(WindowPlatformFailureReason.OperationFailed, refusal.Reason);

        window.WindowMode = WindowMode.Windowed;
        Assert.Equal(WindowMode.Windowed, window.CurrentDisplay.WindowMode);
        DeferFullscreenEntry(true);
        Fullscreen(Window(title), true);
        window.Run(_ =>
        {
            Assert.Equal(WindowMode.Windowed, window.WindowMode);
            window.Close();
        });
    }

    internal static void ReplayRefusedDisplay()
    {
        using var window = CreateWindow("refused display");
        EnableFullscreenControls();
        window.Show();
        DeferFullscreenEntry(false);
        Assert.Throws<NativeWindowException>(() => window.WindowMode = WindowMode.ExclusiveFullscreen);
        uint id = Window("refused display");
        Assert.Equal(0, HasDisplayMode(id));
        Fullscreen(id, true);
        window.Run(_ =>
        {
            Assert.Equal(WindowMode.ExclusiveFullscreen, window.WindowMode);
            window.Close();
        });
    }

    internal static void ReplayReentrantControl()
    {
        using var window = CreateWindow("active control");
        using var sibling = CreateWindow("sibling control");
        EnableFullscreenControls();
        window.Show();
        DeferFullscreenEntry(true);
        Exception? disposalError = null;
        ControlCallback callback = () => disposalError = Record.Exception(sibling.Dispose);
        OnSync(callback);
        try { window.WindowMode = WindowMode.ExclusiveFullscreen; }
        finally
        {
            OnSync(null);
            GC.KeepAlive(callback);
        }
        Assert.Equal(WindowPlatformFailureReason.OperationInProgress, Assert.IsType<NativeWindowException>(disposalError).Reason);
        Assert.True(sibling.Exists);
        sibling.Resize(91, 67);
        Assert.Equal((91, 67), (sibling.WindowWidth, sibling.WindowHeight));
        Assert.Equal(WindowMode.ExclusiveFullscreen, window.WindowMode);
    }
}
