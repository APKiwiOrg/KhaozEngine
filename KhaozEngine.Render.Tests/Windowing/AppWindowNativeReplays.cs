using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Platform;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public partial class InputAccumulatorTests
{
    [NativeTheory]
    [InlineData("focus")]
    [InlineData("buffers")]
    public Task Native_provider_publishes_ordered_edges_and_recovers_batches(string scenario) => Run(scenario);

    [NativeFact]
    public Task Native_gestures_follow_focus_order_and_window_ownership() => Run("gestures");

    internal static void ReplayNativeGestures()
    {
        using var primary = CreateWindow("gesture source");
        using var other = CreateWindow("other gesture window");
        uint first = Window("gesture source");
        uint second = Window("other gesture window");
        Vector2 anchor = new(28, 28.5f);
        PointerGestureSample[] samples =
        [
            new(PointerGestureKind.PreciseScroll, PointerGestureSource.MacOSNative,
                PointerGestureInputPhase.Began, anchor, new(0.25f, -0.75f), commandDown: true),
            new(PointerGestureKind.PreciseScroll, PointerGestureSource.MacOSNative,
                PointerGestureInputPhase.Changed, anchor, new(0f, -0.5f), commandDown: true, isMomentum: true),
            new(PointerGestureKind.PreciseScroll, PointerGestureSource.MacOSNative,
                PointerGestureInputPhase.Ended, anchor, commandDown: true, isMomentum: true),
            new(PointerGestureKind.Magnify, PointerGestureSource.MacOSNative,
                PointerGestureInputPhase.Changed, anchor, scaleFactor: 1.25f, commandDown: true),
        ];

        var failure = primary.NativeGestureFailure;
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            Assert.Equal(NativeGestureFailureStage.Install, Assert.IsType<NativeGestureFailure>(failure).Stage);
        else
            Assert.Null(failure);

        Focus(first);
        foreach (var sample in samples)
            Gesture(new(first, sample));
        Gesture(new(second, samples[0]));
        primary.Run(frame =>
        {
            Assert.Equal(samples, frame.Input.Gestures.Samples);
            Assert.Equal(0f, frame.Input.ScrollDelta);
            Assert.Empty(other.NativeInput.Gestures.Samples);
            primary.Close();
        });

        primary.Dispose();
        Assert.Equal(failure, primary.NativeGestureFailure);
        Focus(second);
        Gesture(new(second, samples[3]));
        other.Run(frame =>
        {
            Assert.Equal(samples[3], Assert.Single(frame.Input.Gestures.Samples));
            other.Close();
        });
    }

    internal static void ReplayNativeFocus()
    {
        using var window = CreateWindow("focus replay");
        window.Show();
        uint id = Window("focus replay");
        Focus(id);
        KeyDown(id, ScanCode.A);
        PlatformReplayProcess.Pointer(id, 20, 30, button: true);
        int step = 0;

        window.Run(frame =>
        {
            var input = frame.Input;
            Assert.True(input.TextInputAvailable);
            switch (step++)
            {
                case 0:
                    Assert.True(input.WindowFocused);
                    Assert.True(input.WasPressed(Key.A));
                    Assert.True(input.IsDown(MouseButton.Left));
                    Assert.Empty(input.KeysRepeated);
                    Assert.Equal(string.Empty, input.TextInput);
                    KeyDown(id, ScanCode.A, repeat: true);
                    Text(id, committed: false);
                    Focus(0);
                    break;
                case 1:
                    Assert.False(input.WindowFocused);
                    Assert.True(input.WasRepeated(Key.A));
                    Assert.False(input.WasPressed(Key.A));
                    Assert.True(input.WasReleased(Key.A));
                    Assert.True(input.WasReleased(MouseButton.Left));
                    Assert.Empty(input.KeysDown);
                    Assert.Empty(input.MouseDown);
                    Assert.Equal(string.Empty, input.TextInput);
                    Focus(id);
                    KeyDown(id, ScanCode.KeypadEnter);
                    Text(id, committed: true);
                    break;
                case 2:
                    Assert.True(input.WindowFocused);
                    Assert.True(input.WasPressed(Key.Enter));
                    Assert.Empty(input.KeysRepeated);
                    Assert.Equal("\u00e9\U0001f33f", input.TextInput);
                    window.Close();
                    break;
                default: throw new InvalidOperationException("Unexpected replay frame.");
            }
        });
        Assert.Equal(3, step);
    }

    internal static void ReplayNativeBuffers()
    {
        using var window = CreateWindow("overflow source");
        using var secondary = CreateWindow("isolated recipient");
        window.Show();
        uint first = Window("overflow source");
        uint second = Window("isolated recipient");
        Focus(first);
        KeyDown(first, ScanCode.A);
        PlatformReplayProcess.Pointer(first, 12, 16, button: true);
        Wheel(first, 40);
        uint pad = AttachPad();
        Assert.NotEqual(0u, pad);
        SetPad(pad, true, short.MinValue);
        int step = 0;

        window.Run(frame =>
        {
            var input = frame.Input;
            switch (step++)
            {
                case 0:
                    Assert.True(input.IsDown(Key.A));
                    Assert.True(input.IsDown(MouseButton.Left));
                    var heldPad = Assert.Single(input.Gamepads);
                    Assert.True(heldPad.IsDown(GamepadButton.A));
                    Assert.Equal(new Vector2(0, -1), heldPad.LeftStick);
                    Assert.Equal(-10f, input.HorizontalScrollDelta);
                    Assert.Equal(-30f, input.ScrollDelta);
                    Assert.Equal(40, input.Gestures.Samples.Count);
                    Assert.All(input.Gestures.Samples, sample =>
                    {
                        Assert.Equal(new Vector2(14, 19), sample.PositionPixels);
                        Assert.Equal(new Vector2(-0.25f, -0.75f), sample.ScrollDelta);
                        Assert.True(sample.CommandDown);
                    });
                    var consumed = input.WithoutScroll();
                    Assert.Empty(consumed.Gestures.Samples);
                    Assert.Equal(0f, consumed.ScrollDelta);
                    Assert.Equal(0f, consumed.HorizontalScrollDelta);
                    Assert.Equal(0f, secondary.NativeInput.ScrollDelta);
                    DetachPad(pad);
                    Wheel(first, 1025);
                    Wheel(second);
                    Assert.Equal(0f, secondary.NativeInput.ScrollDelta);
                    break;
                case 1:
                    Assert.True(input.WindowFocused);
                    Assert.True(input.WasReleased(Key.A));
                    Assert.True(input.WasReleased(MouseButton.Left));
                    Assert.Empty(input.KeysDown);
                    Assert.Empty(input.MouseDown);
                    Assert.Empty(input.Gamepads);
                    Assert.Empty(secondary.NativeInput.Gamepads);
                    Assert.Equal(0f, input.ScrollDelta);
                    Assert.Empty(input.Gestures.Samples);
                    Assert.Equal(-0.75f, secondary.NativeInput.ScrollDelta);
                    KeyDown(first, ScanCode.B);
                    break;
                case 2:
                    Assert.True(input.WindowFocused);
                    Assert.True(input.WasPressed(Key.B));
                    Assert.False(input.WasReleased(Key.A));
                    Assert.Equal(0f, secondary.NativeInput.ScrollDelta);
                    window.Close();
                    break;
                default: throw new InvalidOperationException("Unexpected replay frame.");
            }
        });
        Assert.Equal(3, step);
    }
}

public sealed partial class InputAccumulatorPointsTests
{
    [NativeFact]
    public Task Native_capture_anchors_hit_testing_and_resets_motion_at_transitions() => Run("capture", "dummy");

    [NativeFact]
    public Task Native_capture_refusal_preserves_live_uncaptured_input() => Run("capture-unsupported");

    internal static void ReplayNativeCaptureUnavailable()
    {
        using var window = CreateWindow("uncaptured replay");
        window.Show();
        uint id = Window("uncaptured replay");
        Focus(id);
        PlatformReplayProcess.Pointer(id, 10, 20);
        int step = 0;

        window.Run(frame =>
        {
            if (step++ == 0)
            {
                window.SetPointerCaptured(true);
                PlatformReplayProcess.Pointer(id, 24, 25, 14, 5);
                return;
            }

            Assert.False(frame.Input.PointerCaptured);
            Assert.Equal(new Vector2(24, 25), frame.Input.MousePosition);
            Assert.Equal(new Vector2(14, 5), frame.Input.MouseDeltaPoints);
            window.Close();
        });
        Assert.Equal(2, step);
    }

    internal static void ReplayNativeCapture()
    {
        using var window = CreateWindow("capture replay");
        window.Show();
        uint id = Window("capture replay");
        Focus(id);
        PlatformReplayProcess.Pointer(id, 10, 20, 10, 20);
        KeyDown(id, ScanCode.A);
        int step = 0;
        var anchor = new Vector2(24, 25);

        window.Run(frame =>
        {
            var input = frame.Input;
            switch (step++)
            {
                case 0:
                    Assert.Equal(new Vector2(10, 20), input.MousePosition);
                    Assert.Equal(Vector2.Zero, input.MouseDeltaPoints);
                    window.SetPointerCaptured(true);
                    PlatformReplayProcess.Pointer(id, anchor.X, anchor.Y, 14, 5);
                    break;
                case 1:
                    Assert.True(input.PointerCaptured);
                    Assert.Equal(anchor, input.MousePosition);
                    Assert.Equal(Vector2.Zero, input.MouseDelta);
                    Assert.Equal(Vector2.Zero, input.MouseDeltaPoints);
                    PlatformReplayProcess.Pointer(id, 100, 200, 3, -2);
                    break;
                case 2:
                    Assert.True(input.PointerCaptured);
                    Assert.Equal(anchor, input.MousePosition);
                    Assert.Equal(new Vector2(3, -2), input.MouseDeltaPoints);
                    Assert.Equal(input.MouseDeltaPoints, input.MouseDelta);
                    KeyDown(id, ScanCode.A, repeat: true);
                    Text(id, committed: false);
                    Focus(0);
                    PlatformReplayProcess.Pointer(id, 50, 29, 26, 4);
                    break;
                case 3:
                    Assert.False(input.PointerCaptured);
                    Assert.False(input.WindowFocused);
                    Assert.True(input.WasRepeated(Key.A));
                    Assert.True(input.WasReleased(Key.A));
                    Assert.Equal(string.Empty, input.TextInput);
                    Assert.Equal(Vector2.Zero, input.MouseDeltaPoints);
                    Assert.Equal(new Vector2(50, 29), input.MousePosition);
                    Focus(id);
                    Text(id, committed: true);
                    break;
                case 4:
                    Assert.False(input.PointerCaptured);
                    Assert.True(input.WindowFocused);
                    Assert.Equal("\u00e9\U0001f33f", input.TextInput);
                    PlatformReplayProcess.Pointer(id, 53, 31, 3, 2);
                    break;
                case 5:
                    Assert.Equal(new Vector2(53, 31), input.MousePosition);
                    Assert.Equal(new Vector2(3, 2), input.MouseDelta);
                    Assert.Equal(new Vector2(3, 2), input.MouseDeltaPoints);
                    PlatformReplayProcess.Pointer(id, anchor.X, anchor.Y);
                    break;
                case 6:
                    Assert.Equal(anchor, input.MousePosition);
                    Assert.Equal(Vector2.Zero, input.MouseDelta);
                    Assert.Equal(Vector2.Zero, input.MouseDeltaPoints);
                    PlatformReplayProcess.Pointer(id, anchor.X + 4, anchor.Y - 2, 4, -2);
                    break;
                case 7:
                    Assert.Equal(anchor + new Vector2(4, -2), input.MousePosition);
                    Assert.Equal(new Vector2(4, -2), input.MouseDelta);
                    Assert.Equal(new Vector2(4, -2), input.MouseDeltaPoints);
                    window.Close();
                    break;
                default: throw new InvalidOperationException("Unexpected replay frame.");
            }
        });
        Assert.Equal(8, step);
    }
}

public partial class GamepadStateTests
{
    [NativeFact]
    public Task Native_player_slot_reuse_is_isolated_from_the_disconnected_pad() => Run("gamepad");

    internal static void ReplayNativeReconnect()
    {
        using var window = CreateWindow("gamepad replay");
        uint pad = AttachPad();
        Assert.NotEqual(0u, pad);
        SetPad(pad, true, short.MinValue);
        int step = 0;
        try
        {
            window.Run(frame =>
            {
                var player = Assert.Single(frame.Input.Gamepads);
                Assert.Equal(0, player.Index);
                switch (step++)
                {
                    case 0:
                        Assert.True(player.WasPressed(GamepadButton.A));
                        Assert.Equal(new Vector2(0, -1), player.LeftStick);
                        uint previous = pad;
                        DetachPad(pad);
                        pad = AttachPad();
                        Assert.NotEqual(0u, pad);
                        Assert.NotEqual(previous, pad);
                        break;
                    case 1:
                        Assert.Empty(player.ButtonsDown);
                        Assert.Empty(player.ButtonsReleased);
                        Assert.Equal(Vector2.Zero, player.LeftStick);
                        SetPad(pad, true, short.MaxValue);
                        break;
                    case 2:
                        Assert.True(player.WasPressed(GamepadButton.A));
                        Assert.Equal(new Vector2(0, 1), player.LeftStick);
                        window.Close();
                        break;
                    default: throw new InvalidOperationException("Unexpected replay frame.");
                }
            });
            Assert.Equal(3, step);
        }
        finally
        {
            if (pad != 0) DetachPad(pad);
        }
    }
}

public sealed partial class AppWindowDisposalTests
{
    [NativeTheory]
    [InlineData("fullscreen-windowed")]
    [InlineData("fullscreen-borderless")]
    [InlineData("fullscreen-engine")]
    [InlineData("fullscreen-visible-refusal")]
    [InlineData("fullscreen-hidden-timeout")]
    [InlineData("fullscreen-visible-disconnect")]
    [InlineData("fullscreen-late")]
    [InlineData("fullscreen-rollback-enter")]
    [InlineData("fullscreen-superseded")]
    [InlineData("fullscreen-cancelled")]
    [InlineData("fullscreen-superseded-exit")]
    [InlineData("fullscreen-cancelled-exit")]
    [InlineData("fullscreen-refused-repeat")]
    [InlineData("fullscreen-refused-display")]
    [InlineData("fullscreen-reentry")]
    [InlineData("fullscreen-stale-bounds")]
    [InlineData("fullscreen-size-only")]
    [InlineData("fullscreen-position-only")]
    [InlineData("fullscreen-hidden-engine")]
    [InlineData("fullscreen-declined-engine")]
    public Task Native_fullscreen_reports_actual_mode_and_restores_geometry(string scenario) => Run(scenario);

    internal static void ReplayNativeFullscreen(WindowMode previous, bool resizeBeforeEntry = false,
        bool overrideSize = true, bool overridePosition = true)
    {
        using var window = CreateWindow("fullscreen replay");
        EnableFullscreenControls();
        window.Show();
        window.Resize(91, 67);
        window.MoveTo(31, 47);
        window.WindowMode = previous;
        var original = window.CurrentDisplay;
        uint id = Window("fullscreen replay");
        int step = 0;
        window.Run(_ =>
        {
            switch (step++)
            {
                case 0:
                    Assert.Equal(previous, window.CurrentDisplay.WindowMode);
                    if (resizeBeforeEntry)
                    {
                        window.Resize(103, 79);
                        window.MoveTo(43, 59);
                        original = window.CurrentDisplay;
                    }
                    Fullscreen(id, true);
                    break;
                case 1:
                    Assert.Equal(WindowMode.ExclusiveFullscreen, window.WindowMode);
                    Assert.Equal(WindowMode.ExclusiveFullscreen, window.CurrentDisplay.WindowMode);
                    if (!resizeBeforeEntry && overrideSize) window.Resize(103, 79);
                    if (!resizeBeforeEntry && overridePosition) window.MoveTo(43, 59);
                    Assert.Equal((original.Width, original.Height), (window.WindowWidth, window.WindowHeight));
                    Fullscreen(id, false);
                    if (overridePosition != overrideSize)
                        RestoreCompositorBounds(id, 57, 73, 117, 83);
                    break;
                case 2:
                    Assert.Equal(previous, window.CurrentDisplay.WindowMode);
                    var restored = window.CurrentDisplay;
                    var windowedBounds = (overridePosition ? 43 : 57, overridePosition ? 59 : 73,
                        overrideSize ? 103 : 117, overrideSize ? 79 : 83);
                    Assert.Equal(previous == WindowMode.Windowed ? windowedBounds
                        : (original.X, original.Y, original.Width, original.Height),
                        (restored.X, restored.Y, restored.Width, restored.Height));
                    window.WindowMode = WindowMode.Windowed;
                    Assert.Equal(windowedBounds, (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight));
                    window.Close();
                    break;
                default: throw new InvalidOperationException("Unexpected fullscreen replay frame.");
            }
        });
        Assert.Equal(3, step);
    }

    internal static void ReplayDeferredEngineFullscreen(bool accepted)
    {
        using var window = CreateWindow("deferred fullscreen");
        EnableFullscreenControls();
        DeferFullscreenEntry(accepted);
        window.WindowMode = WindowMode.ExclusiveFullscreen;
        window.Resize(103, 79);
        window.MoveTo(43, 59);
        window.Show();

        if (!accepted)
        {
            Assert.Equal(WindowMode.Windowed, window.WindowMode);
            Assert.Equal(WindowMode.Windowed, window.CurrentDisplay.WindowMode);
            Assert.Equal((43, 59, 103, 79), (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight));
            window.Resize(113, 87);
            Assert.Equal((113, 87), (window.WindowWidth, window.WindowHeight));
            var refusal = Assert.Throws<NativeWindowException>(() => { window.WindowMode = WindowMode.ExclusiveFullscreen; });
            Assert.Equal(WindowPlatformFailureReason.OperationFailed, refusal.Reason);
            return;
        }

        uint id = Window("deferred fullscreen");
        int step = 0;
        window.Run(_ =>
        {
            switch (step++)
            {
                case 0:
                    Assert.Equal(WindowMode.ExclusiveFullscreen, window.CurrentDisplay.WindowMode);
                    Fullscreen(id, false);
                    break;
                case 1:
                    var restored = window.CurrentDisplay;
                    Assert.Equal(WindowMode.Windowed, restored.WindowMode);
                    Assert.Equal((43, 59, 103, 79), (restored.X, restored.Y, restored.Width, restored.Height));
                    window.Close();
                    break;
                default: throw new InvalidOperationException("Unexpected deferred fullscreen frame.");
            }
        });
        Assert.Equal(2, step);
    }

    internal static void ReplayFullscreenFailure(FullscreenReply outcome, bool hidden, bool late = false)
    {
        using var window = CreateWindow("fullscreen fault");
        EnableFullscreenControls();
        uint id = Window("fullscreen fault");
        Assert.Equal(1, SetDeferredFullscreenEntry(outcome));
        if (hidden)
        {
            window.WindowMode = WindowMode.ExclusiveFullscreen;
            window.Resize(103, 79);
            window.MoveTo(43, 59);
        }
        else window.Show();

        var error = Assert.Throws<NativeWindowException>(() =>
        {
            if (hidden) window.Show();
            else window.WindowMode = WindowMode.ExclusiveFullscreen;
        });
        Assert.Equal(WindowPlatformFailureReason.OperationFailed, error.Reason);
        Assert.Equal(WindowMode.Windowed, window.WindowMode);
        Assert.Equal(window.WindowMode, window.CurrentDisplay.WindowMode);
        Assert.Equal(1, Bordered(id));
        if (hidden)
            Assert.Equal((43, 59, 103, 79), (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight));
        window.Resize(111, 81);
        Assert.Equal((111, 81), (window.WindowWidth, window.WindowHeight));
        if (!late)
        {
            DeferFullscreenEntry(true);
            window.WindowMode = WindowMode.ExclusiveFullscreen;
            Assert.Equal(WindowMode.ExclusiveFullscreen, window.CurrentDisplay.WindowMode);
            return;
        }

        Fullscreen(id, true);
        int step = 0;
        window.Run(_ =>
        {
            if (step++ == 0)
            {
                Assert.Equal(WindowMode.ExclusiveFullscreen, window.WindowMode);
                window.Resize(121, 89);
                Fullscreen(id, false);
                RestoreCompositorBounds(id, 57, 73, 117, 83);
                return;
            }
            Assert.Equal(WindowMode.Windowed, window.WindowMode);
            Assert.Equal((57, 73, 121, 89), (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight));
            window.Close();
        });
    }

    internal static void ReplayEngineFullscreen()
    {
        using var window = CreateWindow("engine fullscreen replay");
        EnableFullscreenControls();
        window.Show();
        int step = 0;
        window.Run(_ =>
        {
            switch (step++)
            {
                case 0:
                    window.WindowMode = WindowMode.ExclusiveFullscreen;
                    break;
                case 1:
                    Assert.Equal(WindowMode.ExclusiveFullscreen, window.CurrentDisplay.WindowMode);
                    window.Resize(103, 79);
                    window.WindowMode = WindowMode.Windowed;
                    window.WindowMode = WindowMode.ExclusiveFullscreen;
                    window.WindowMode = WindowMode.Windowed;
                    break;
                case 2:
                    Assert.Equal(WindowMode.Windowed, window.CurrentDisplay.WindowMode);
                    Assert.Equal((103, 79), (window.WindowWidth, window.WindowHeight));
                    window.Close();
                    break;
                default: throw new InvalidOperationException("Unexpected fullscreen replay frame.");
            }
        });
        Assert.Equal(3, step);
    }

    [NativeFact]
    public Task Native_clipboard_registration_belongs_to_the_latest_live_owner() => Run("clipboard");

    internal static void ReplayNativeClipboard()
    {
        using var first = CreateWindow("first clipboard owner");
        string firstText = "Khaoz \u00e9\U0001f33f" + new string('x', 300);
        Assert.True(ClipboardInterop.WriteRegisteredText(firstText));
        Assert.Equal((true, firstText), ClipboardInterop.ReadRegisteredText());

        using var second = CreateWindow("second clipboard owner");
        first.Dispose();
        const string secondText = "second owner";
        Assert.True(ClipboardInterop.WriteRegisteredText(secondText));
        Assert.Equal((true, secondText), ClipboardInterop.ReadRegisteredText());

        second.Dispose();
        Assert.False(ClipboardInterop.ReadRegisteredText().Produced);
    }

    [NativeFact]
    public Task Native_disposal_is_owner_bound_and_last_window_shuts_down_the_session() => Run("disposal");

    [NativeTheory]
    [InlineData("disposal-close-retry")]
    [InlineData("disposal-close-failure")]
    public Task Native_disposal_reports_gpu_close_outcome_and_retains_only_pending_windows(string scenario) => Run(scenario);

    [NativeTheory]
    [InlineData("disposal-from-prepare")]
    [InlineData("disposal-from-record")]
    [InlineData("disposal-from-filter")]
    public Task Native_disposal_refuses_frame_callbacks_before_teardown(string scenario) => Run(scenario);

    [NativeFact]
    public Task Shipping_native_provider_refuses_presentation_on_the_offscreen_driver() =>
        Run("shipping", fixture: false);

    internal static void ReplayNativeDisposal()
    {
        Assert.Equal((0, 0), AppWindow.PrimaryScreenSize());
        using var first = CreateWindow("first disposal");
        Environment.SetEnvironmentVariable("KE_WINDOW_PROVIDER", null);
        using var second = CreateWindow("second disposal");
        Window("first disposal");
        Window("second disposal");
        Assert.NotEqual((0, 0), AppWindow.PrimaryScreenSize());

        Exception? error = null;
        var wrongOwner = new Thread(() => error = Record.Exception(first.Dispose));
        wrongOwner.Start();
        wrongOwner.Join();
        Assert.Equal(WindowPlatformFailureReason.WrongOwner, Assert.IsType<NativeWindowException>(error).Reason);
        Assert.True(first.Exists);
        Window("first disposal");

        first.Dispose();
        first.Dispose();
        Assert.False(first.Exists);
        Assert.Equal(0u, FindWindow("first disposal"));
        Window("second disposal");

        second.Dispose();
        Assert.Equal(0u, Initialized());
        Assert.Equal((0, 0), AppWindow.PrimaryScreenSize());
    }

    internal static void ReplayNativeGpuClose(bool inconclusive)
    {
        const string title = "GPU close replay";
        var failure = new VulkanResultException(inconclusive ? VulkanResultRefusal.PresentationCloseInconclusive
            : VulkanResultRefusal.CompletionWaitInconclusive, "Injected close result");
        bool canClose = false;
        bool gpuHoldsWindow = inconclusive;
        uint id = 0;
        var window = CreateWindow(title, new FakeGpuDevice(GpuBackendKind.VulkanNative)
        {
            OnDispose = () =>
            {
                if (!canClose) throw failure;
                if (FindWindow(title) == id) gpuHoldsWindow = false;
            },
        });
        window.Show();
        id = Window(title);
        Assert.Equal(1, IsVisible(id));

        Exception? error = Record.Exception(window.Dispose);
        if (inconclusive)
        {
            Assert.Same(failure, error);
            Assert.True(gpuHoldsWindow);
            Assert.Equal(id, FindWindow(title));
            Assert.Equal(0, IsVisible(id));

            var wrongOwner = new Thread(() => error = Record.Exception(window.Dispose));
            wrongOwner.Start();
            wrongOwner.Join();
            Assert.Equal(WindowPlatformFailureReason.WrongOwner, Assert.IsType<NativeWindowException>(error).Reason);
            Assert.Equal(id, FindWindow(title));

            canClose = true;
            window.Dispose();
            Assert.False(gpuHoldsWindow);
        }
        else Assert.Same(failure, Assert.Single(Assert.IsType<GpuDiagnosticFailureException>(error).Failures).Error);

        Assert.Equal(0u, FindWindow(title));
        window.Dispose();
        Assert.Equal(0u, Initialized());
    }

    internal static void ReplayNativeFrameDisposal(string phase)
    {
        const string title = "frame disposal replay";
        bool gpuAlive = true;
        bool firstFrame = true;
        bool refused = false;
        var window = CreateWindow(title, new FakeGpuDevice { OnDispose = () => gpuAlive = false });
        uint id = Window(title);
        if (phase == "filter") window.InputFilter = input =>
        {
            if (!firstFrame) Check();
            return input;
        };
        window.Run(_ =>
        {
            if (phase == "record") Check();
            if (!firstFrame && !refused) window.Close();
            firstFrame = false;
        }, phase == "prepare" ? _ => Check() : null);
        Assert.True(refused);
        Assert.False(window.Exists);
        Assert.Equal(id, FindWindow(title));

        window.Dispose();
        Assert.False(gpuAlive);
        Assert.Equal(0u, FindWindow(title));

        void Check()
        {
            Assert.Throws<InvalidOperationException>(window.Dispose);
            refused = true;
            Assert.True(gpuAlive);
            Assert.Equal(id, FindWindow(title));
            window.Close();
        }
    }

    [NativeFact]
    public Task Native_loop_services_input_while_minimized_and_resizes_before_rendering_again() => Run("drawable");

    internal static void ReplayNativeDrawable()
    {
        var resizeHistory = new List<(uint Width, uint Height)>();
        (uint Width, uint Height)[]? firstDrawableSizes = null;
        using var window = CreateWindow("drawable replay",
            new FakeGpuDevice
            {
                OnResizeSwapchain = (width, height) => resizeHistory.Add((width, height)),
                OnAcquireSwapchainFramebuffer = () => firstDrawableSizes ??= resizeHistory.ToArray(),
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
                    Assert.Empty(resizeHistory);
                    window.Resize(72, 54);
                    window.Resize(96, 72);
                    KeyDown(id, ScanCode.C);
                    break;
                case 1:
                    Assert.True(frame.RenderSuppressed);
                    Assert.True(frame.Input.WasPressed(Key.C));
                    Assert.Empty(resizeHistory);
                    Minimized(id, false);
                    break;
                case 2:
                    Assert.False(frame.RenderSuppressed);
                    Assert.Equal((96, 72), (frame.Width, frame.Height));
                    Assert.Equal(new[] { (96u, 72u) }, firstDrawableSizes);
                    window.Close();
                    break;
                default: throw new InvalidOperationException("Unexpected replay frame.");
            }
        });
        Assert.Equal(3, step);
    }

    internal static void ReplayNativeHandleRefusal()
    {
        var unsupported = Assert.ThrowsAny<NotSupportedException>(() => new AppWindow("offscreen", 64, 48));
        Assert.Equal(NativeWindowHandleFailureReason.NoNativeHandles,
            Assert.IsType<NativeWindowHandleException>(unsupported).Reason);
        Assert.Equal((0, 0), AppWindow.PrimaryScreenSize());
    }
}
