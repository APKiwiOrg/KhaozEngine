using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class AppWindowDisposalTests
{
    internal static void ReplayNativeDrawable()
    {
        var calls = new List<string>();
        using var window = CreateWindow("drawable replay",
            new HostResumeDevice(() => calls.Add("resume"))
            {
                OnResizeSwapchain = (width, height) => calls.Add($"resize {width}x{height}"),
                OnAcquireSwapchainFramebuffer = () => calls.Add("bind"),
            });
        window.RendererInitializesSwapchain = false;
        window.Show();
        uint id = Window("drawable replay");
        Focus(id);
        Minimized(id, true);
        int step = 0;
        window.Run(frame =>
        {
            switch (step++)
            {
                case 0:
                    Assert.True(frame.RenderSuppressed);
                    Assert.Equal((0, 0), (frame.Width, frame.Height));
                    Assert.Empty(calls);
                    window.Resize(72, 54);
                    window.Resize(96, 72);
                    KeyDown(id, ScanCode.C);
                    break;
                case 1:
                    Assert.True(frame.RenderSuppressed);
                    Assert.True(frame.Input.WasPressed(Key.C));
                    Assert.Empty(calls);
                    Minimized(id, false);
                    break;
                case 2:
                    Assert.False(frame.RenderSuppressed);
                    Assert.Equal((96, 72), (frame.Width, frame.Height));
                    Assert.Equal(["resize 96x72", "resume", "bind"], calls);
                    calls.Clear();
                    Minimized(id, true);
                    break;
                case 3:
                    Assert.True(frame.RenderSuppressed);
                    Assert.Empty(calls);
                    Minimized(id, false);
                    break;
                case 4:
                    Assert.Equal(["resume", "bind"], calls);
                    calls.Clear();
                    break;
                case 5:
                    Assert.Equal(["bind"], calls);
                    window.Close();
                    break;
                default: throw new InvalidOperationException("Unexpected replay frame.");
            }
        });
        Assert.Equal(6, step);
    }

    internal static void ReplayUnshownPace()
    {
        ulong presents = 0;
        bool shown = true;
        using var window = CreateWindow("unshown replay", new PresentCountDevice(() => shown ? ++presents : presents));
        window.Show();
        Focus(Window("unshown replay"));
        (bool Shown, int CapHz, int PaceHz)[] rows =
            [(true, 0, 0), (false, 0, 60), (false, 144, 60), (false, 30, 30), (true, 144, 144), (true, 0, 0)];
        int turn = 0;
        window.Run(_ =>
        {
            // A cap counts from the next frame, so each row takes two.
            if (turn % 2 == 0)
            {
                int row = turn / 2;
                if (row > 0) Assert.Equal(rows[row - 1], rows[row - 1] with { PaceHz = window.PaceHz });
                if (row == rows.Length) window.Close();
                else (shown, window.FrameCapHz) = (rows[row].Shown, rows[row].CapHz);
            }
            turn++;
        });
        Assert.Equal(2 * rows.Length + 1, turn);
    }

    internal static void ReplayNativeLeasedDestroy(bool vulkan)
    {
        const string title = "leased window replay";
        Exception failure = vulkan
            ? new VulkanResultException(VulkanResultRefusal.CompletionWaitInconclusive, "Injected close failure")
            : new InvalidOperationException("Injected close failure");
        int attempt = 0;
        nint token = 0;
        var window = CreateWindow(title, new FakeGpuDevice(vulkan ? GpuBackendKind.VulkanNative : GpuBackendKind.Vulkan)
        {
            OnDispose = () =>
            {
                if (attempt == 1) throw failure;
                if (attempt == 3) Lease(token, held: false);
            },
        });
        token = window.NativeWindowForTests;
        window.Show();
        uint id = Window(title);
        Lease(token, held: true);
        Assert.Equal(1, IsVisible(id));

        attempt = 1;
        var close = Assert.IsType<GpuDiagnosticFailureException>(Refuse().InnerException);
        Assert.Same(failure, Assert.Single(close.Failures).Error);
        attempt = 2;
        Assert.Null(Refuse().InnerException);

        attempt = 3;
        Assert.Same(vulkan ? close : null, Record.Exception(window.Dispose));
        Assert.True(window.IsDisposed);
        Assert.Equal(0u, FindWindow(title));
        window.Dispose();
        Assert.Equal(0u, Initialized());

        NativeWindowException Refuse()
        {
            var refusal = Assert.Throws<NativeWindowException>(window.Dispose);
            Assert.Equal(WindowPlatformFailureReason.WindowLeased, refusal.Reason);
            Assert.Null(refusal.BackendFailure);
            Assert.False(window.IsDisposed);
            Assert.Equal(id, FindWindow(title));
            Assert.Equal(0, IsVisible(id));
            return refusal;
        }
    }

    sealed class HostResumeDevice(Action resume) : FakeGpuDevice, IGpuWindowHostResume
    {
        void IGpuWindowHostResume.ResumePresentation() => resume();
    }

    sealed class PresentCountDevice(Func<ulong> presents) : FakeGpuDevice, IGpuPresentCount
    {
        ulong IGpuPresentCount.Presents => presents();
    }
}
