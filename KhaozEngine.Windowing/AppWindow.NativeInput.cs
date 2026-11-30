using System;
using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Text;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_platform_event_kind;
using static KhaozEngine.Native.Interop.khaoz_platform_window_flag;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    khaoz_platform_event[] _nativeEvents = [];
    khaoz_platform_gamepad[] _nativePads = [];
    byte[] _nativeText = [];
    khaoz_platform_metrics _nativeMetrics;
    int? _nativePadCount;
    Vector2 _nativeRelativePoints;
    Vector2 _nativeRelativePixels;
    Vector2? _nativeAnchorPixels;
    bool _nativeResetMotion;
    readonly NativeGamepadReader _nativeGamepads = new();
    internal InputState NativeInput { get; private set; } = InputState.Empty;

    void RunNative(Action<Frame> onFrame, Action<Frame>? onPrepare)
    {
        RequireNativeOwner();
        if (s_nativeRunActive)
            throw new InvalidOperationException("Only one native window can run on the UI thread at a time.");
        if (!Exists) return;

        s_nativeRunActive = true;
        try
        {
            Show();
            ApplyLaunchPlacement();
            var clock = Stopwatch.StartNew();
            double previous = 0;
            Action<Frame> record = FrameRecorder(onFrame);
            while (Exists)
            {
                PumpNativeWindows();
                if (!Exists) break;

                var m = _nativeMetrics;
                var size = (m.drawable_width, m.drawable_height);
                if (!_minimized && size.drawable_width > 0 && size.drawable_height > 0 && size != _nativeSwapchainSize)
                {
                    _device.ResizeSwapchain((uint)size.drawable_width, (uint)size.drawable_height);
                    _nativeSwapchainSize = size;
                }

                double now = clock.Elapsed.TotalSeconds;
                RunFrame(now - previous, NativeInput, size.drawable_width, size.drawable_height,
                    m.bounds.width, m.bounds.height, m.content_scale_x, m.content_scale_y, clock, onPrepare, record);
                previous = now;
            }
        }
        finally
        {
            s_nativeRunActive = false;
        }
    }

    unsafe void PumpNativeWindows()
    {
        khaoz_platform_result result;
        CheckNative(khaoz_platform_pump(&result), result, "pump window events");
        foreach (var window in s_nativeWindows!)
        {
            if (!window.Exists) continue;
            bool batchAccepted = window.CollectNativeInput();
            if (batchAccepted && window == this && window.Exists && ApplyNativeCapture())
                CollectNativeInput();
            window.PublishNativeInput();
        }
    }

    unsafe bool CollectNativeInput()
    {
        int status = PollNativeInput(0, out khaoz_platform_poll_result batch);
        if (status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
        {
            Grow(ref _nativeEvents, batch.event_count, 32);
            Grow(ref _nativePads, batch.gamepad_count, 4);
            Grow(ref _nativeText, batch.text_bytes, 128);
            status = PollNativeInput(batch.batch_id, out batch);
        }

        _nativeMetrics = batch.metrics;
        _minimized = HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_MINIMIZED);
        _nativeClosed |= HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_CLOSE_REQUESTED);
        bool overflow = status == (int)KHAOZ_ERROR_FAULTED &&
            batch.result.reason == (uint)khaoz_platform_reason.KHAOZ_PLATFORM_REASON_OVERFLOW;

        if (overflow)
        {
            _nativePadCount = null;
            ResetNativeInput(HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_FOCUSED));
            bool captured = HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_CAPTURED);
            if (!captured || !_pointerCaptured) _nativeAnchorPixels = null;
            _pointerCaptured = captured;
            return false;
        }

        CheckNative(status, batch.result, "read window input");
        var text = _nativeText.AsSpan(0, checked((int)batch.text_bytes));
        foreach (ref readonly var e in _nativeEvents.AsSpan(0, checked((int)batch.event_count)))
            RecordNativeEvent(e, text);
        _nativePadCount = checked((int)batch.gamepad_count);
        return true;
    }

    unsafe int PollNativeInput(ulong batchId, out khaoz_platform_poll_result batch)
    {
        fixed (khaoz_platform_event* events = _nativeEvents)
        fixed (khaoz_platform_gamepad* pads = _nativePads)
        fixed (byte* text = _nativeText)
        fixed (khaoz_platform_poll_result* result = &batch)
        {
            khaoz_platform_poll_request request = new()
            {
                size = (uint)sizeof(khaoz_platform_poll_request),
                version = KHAOZ_PLATFORM_RECORD_VERSION,
                batch_id = batchId,
                events = events,
                gamepads = pads,
                text = (sbyte*)text,
                event_capacity = (uint)_nativeEvents.Length,
                gamepad_capacity = (uint)_nativePads.Length,
                text_capacity = (uint)_nativeText.Length,
            };
            return khaoz_platform_window_poll(NativeWindow, &request, result);
        }
    }

    static void Grow<T>(ref T[] buffer, uint required, int minimum)
    {
        if (required > buffer.Length)
            buffer = new T[Math.Max(Math.Max(minimum, checked((int)required)), checked(buffer.Length * 2))];
    }

    unsafe bool ApplyNativeCapture()
    {
        var action = PointerCapturePolicy.Decide(_captureRequested, _accumulator.IsFocused, _pointerCaptured,
            rawMotionSupported: false, _captureAwaitingRenewal);
        _captureAwaitingRenewal = action.AwaitingRenewal;
        if (action.Captured == _pointerCaptured) return false;

        khaoz_platform_result result;
        int status = khaoz_platform_window_set_capture(NativeWindow, action.Captured ? 1u : 0u, &result);
        if (action.Captured && status == (int)KHAOZ_ERROR_FAULTED &&
            result.reason == (uint)khaoz_platform_reason.KHAOZ_PLATFORM_REASON_OPERATION_FAILED)
        {
            _captureAwaitingRenewal = true;
            return true;
        }
        CheckNative(status, result, "change pointer capture");
        return true;
    }

    void RecordNativeEvent(in khaoz_platform_event e, ReadOnlySpan<byte> text)
    {
        switch ((khaoz_platform_event_kind)e.kind)
        {
            case KHAOZ_PLATFORM_EVENT_KEY_DOWN: _accumulator.OnKeyDown((Key)e.code); break;
            case KHAOZ_PLATFORM_EVENT_KEY_UP: _accumulator.OnKeyUp((Key)e.code); break;
            case KHAOZ_PLATFORM_EVENT_KEY_REPEAT: _accumulator.OnKeyRepeat((Key)e.code); break;
            case KHAOZ_PLATFORM_EVENT_MOUSE_DOWN: _accumulator.OnMouseDown((MouseButton)e.code); break;
            case KHAOZ_PLATFORM_EVENT_MOUSE_UP: _accumulator.OnMouseUp((MouseButton)e.code); break;
            case KHAOZ_PLATFORM_EVENT_TEXT:
                RecordNativeText(text.Slice(checked((int)e.text_offset), checked((int)e.text_bytes)));
                break;
            case KHAOZ_PLATFORM_EVENT_MOUSE_MOVE:
                Vector2 relative = new(e.dx, e.dy);
                _nativeRelativePoints += relative;
                _nativeRelativePixels += relative * EventScale(e);
                break;
            case KHAOZ_PLATFORM_EVENT_CAPTURE:
                _pointerCaptured = e.code != 0;
                _nativeAnchorPixels = _pointerCaptured ? EventPosition(e) : null;
                _nativeResetMotion = true;
                break;
            case KHAOZ_PLATFORM_EVENT_FOCUS:
                if (e.code == 0) _captureAwaitingRenewal = true;
                _accumulator.OnFocusChanged(e.code != 0);
                break;
            case KHAOZ_PLATFORM_EVENT_INPUT_RESET:
                ResetNativeInput(e.code != 0);
                break;
            case KHAOZ_PLATFORM_EVENT_WHEEL:
                Vector2 delta = new(e.dx, e.dy);
                _accumulator.OnScroll(delta);
                if (!_pointerCaptured)
                    _accumulator.OnPointerGesture(NativeGestureNormalization.Wheel(delta, EventPosition(e), CommandDown(e)));
                break;
            case KHAOZ_PLATFORM_EVENT_GESTURE:
                if (!_pointerCaptured)
                    _accumulator.OnPointerGesture(new PointerGestureSample((PointerGestureKind)e.code,
                        (PointerGestureSource)e.gesture_source, (PointerGestureInputPhase)e.gesture_phase,
                        EventPosition(e), new Vector2(e.dx, e.dy), e.scale_factor, CommandDown(e), e.momentum != 0));
                break;
        }
    }

    static Vector2 EventPosition(in khaoz_platform_event e) =>
        new Vector2(e.x, e.y) * EventScale(e);

    static Vector2 EventScale(in khaoz_platform_event e) =>
        PointerMotionScale.Normalize(new Vector2(e.pixel_scale_x, e.pixel_scale_y));

    static bool CommandDown(in khaoz_platform_event e) =>
        (e.modifiers & (uint)(khaoz_platform_modifier.KHAOZ_PLATFORM_MOD_CONTROL |
            khaoz_platform_modifier.KHAOZ_PLATFORM_MOD_SUPER)) != 0;

    void RecordNativeText(ReadOnlySpan<byte> text)
    {
        while (!text.IsEmpty)
        {
            if (Rune.DecodeFromUtf8(text, out Rune rune, out int consumed) == OperationStatus.Done)
                _accumulator.OnTextInput((uint)rune.Value);
            text = text[Math.Max(1, consumed)..];
        }
    }

    void ResetNativeInput(bool focused)
    {
        _accumulator.OnFocusChanged(false);
        _accumulator.OnFocusChanged(focused);
        if (!focused) _captureAwaitingRenewal = true;
        _nativeResetMotion = true;
    }

    void PublishNativeInput()
    {
        var m = _nativeMetrics;
        var scale = PointerMotionScale.Normalize(new Vector2(
            m.bounds.width > 0 ? (float)m.drawable_width / m.bounds.width : 1f,
            m.bounds.height > 0 ? (float)m.drawable_height / m.bounds.height : 1f));
        Vector2 position = new Vector2(m.pointer_x, m.pointer_y) * scale;
        var motion = new InputAccumulator.PointerMotion(
            _nativeRelativePoints, _nativeRelativePixels, _nativeAnchorPixels, _nativeResetMotion);
        var pads = _nativePadCount is int count ? _nativeGamepads.Read(_nativePads.AsSpan(0, count)) : null;
        NativeInput = _accumulator.SnapshotWithPointerMotion(position, HasNativeFlag(m, KHAOZ_PLATFORM_WINDOW_POINTER_VALID),
            m.drawable_width, m.drawable_height, pads, _pointerCaptured, scale, motion);
        _nativeRelativePoints = Vector2.Zero;
        _nativeRelativePixels = Vector2.Zero;
        _nativeResetMotion = false;
    }
}
