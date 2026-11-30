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

    internal static void ReplaySupersededEntry()
    {
        using var window = CreateWindow("superseded entry");
        EnableFullscreenControls();
        window.Show();
        Assert.Equal(1, SetDeferredFullscreenEntry(FullscreenReply.Timeout));
        Assert.Throws<NativeWindowException>(() => window.WindowMode = WindowMode.ExclusiveFullscreen);
        window.WindowMode = WindowMode.Windowed;
        uint id = Window("superseded entry");
        Fullscreen(id, true);
        bool compensated = false;
        window.Run(_ =>
        {
            if (!compensated)
            {
                Assert.Equal(WindowMode.Windowed, window.CurrentDisplay.WindowMode);
                Fullscreen(id, true);
                compensated = true;
                return;
            }
            Assert.Equal(WindowMode.ExclusiveFullscreen, window.WindowMode);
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
