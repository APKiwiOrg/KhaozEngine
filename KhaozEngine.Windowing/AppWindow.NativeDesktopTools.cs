using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_platform_gesture_failure;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    NativeGestureFailure? _nativeGestureFailure;

    unsafe NativeGestureFailure? ReadNativeGestureFailure()
    {
        if (_nativeGestureFailure is null && !_nativeDisposing && !_nativeDisposed &&
            Environment.CurrentManagedThreadId == _nativeOwner)
        {
            khaoz_platform_gesture_status state;
            CheckNative(khaoz_platform_window_gesture_status(NativeWindow, &state), state.result, "read gesture status");
            _nativeGestureFailure ??= DecodeNativeGestureFailure(state.failure);
        }
        return _nativeGestureFailure;
    }

    unsafe void DetachNativeGestures()
    {
        khaoz_platform_gesture_status state;
        CheckNative(khaoz_platform_window_detach_gestures(NativeWindow, &state), state.result, "detach gestures");
        _nativeGestureFailure ??= DecodeNativeGestureFailure(state.failure);
    }

    internal static NativeGestureFailure? DecodeNativeGestureFailure(uint failure) =>
        (khaoz_platform_gesture_failure)failure switch
        {
            KHAOZ_PLATFORM_GESTURE_FAILURE_INSTALL => new(NativeGestureFailureStage.Install, "Could not attach the native gesture hook."),
            KHAOZ_PLATFORM_GESTURE_FAILURE_REMOVE => new(NativeGestureFailureStage.Remove, "Could not detach the native gesture hook."),
            KHAOZ_PLATFORM_GESTURE_FAILURE_CALLBACK => new(NativeGestureFailureStage.Callback, "Could not record a native gesture."),
            _ => null,
        };

    void RecordNativeGesture(in khaoz_platform_event e)
    {
        try
        {
            _accumulator.OnPointerGesture(new PointerGestureSample((PointerGestureKind)e.code,
                (PointerGestureSource)e.gesture_source, (PointerGestureInputPhase)e.gesture_phase,
                EventPosition(e), new Vector2(e.dx, e.dy), e.scale_factor, CommandDown(e), e.momentum != 0));
        }
        catch (ArgumentOutOfRangeException error)
        {
            _nativeGestureFailure ??= new(NativeGestureFailureStage.Callback, "Could not record a native gesture.", error);
        }
    }

    void RegisterNativeClipboard() => RegisterClipboardProvider(ReadNativeClipboard, WriteNativeClipboard);

    string? ReadNativeClipboard()
    {
        Span<byte> buffer = stackalloc byte[256];
        int status = CopyNativeClipboard(buffer, out uint size);
        if (status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
        {
            buffer = new byte[checked((int)size)];
            status = CopyNativeClipboard(buffer, out size);
        }
        return status == (int)KHAOZ_OK ? Encoding.UTF8.GetString(buffer[..checked((int)(size - 1))]) : null;
    }

    unsafe int CopyNativeClipboard(Span<byte> buffer, out uint size)
    {
        fixed (byte* bytes = buffer)
        fixed (uint* required = &size)
        {
            khaoz_platform_result result;
            return khaoz_platform_window_clipboard_read(NativeWindow, (sbyte*)bytes, (uint)buffer.Length, required, &result);
        }
    }

    unsafe bool WriteNativeClipboard(string text)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text + '\0');
        fixed (byte* bytes = utf8)
        {
            khaoz_platform_result result;
            return khaoz_platform_window_clipboard_write(NativeWindow, (sbyte*)bytes, &result) == (int)KHAOZ_OK;
        }
    }

    unsafe void SetNativeIcon(WindowIcon[] icons)
    {
        var pins = new GCHandle[icons.Length];
        var images = new khaoz_platform_icon_image[icons.Length];
        try
        {
            for (int i = 0; i < icons.Length; i++)
            {
                var image = icons[i];
                pins[i] = GCHandle.Alloc(image.Pixels, GCHandleType.Pinned);
                images[i] = new khaoz_platform_icon_image
                {
                    rgba = (byte*)pins[i].AddrOfPinnedObject(),
                    width = image.Width,
                    height = image.Height,
                    byte_count = (uint)image.Pixels.Length,
                };
            }
            fixed (khaoz_platform_icon_image* data = images)
            {
                khaoz_platform_icon_set set = new()
                {
                    size = (uint)sizeof(khaoz_platform_icon_set),
                    version = KHAOZ_PLATFORM_RECORD_VERSION,
                    images = data,
                    image_count = (uint)images.Length,
                };
                khaoz_platform_result result;
                CheckNative(khaoz_platform_window_set_icon(NativeWindow, &set, &result), result, "set window icon");
            }
        }
        finally
        {
            foreach (var pin in pins)
                if (pin.IsAllocated) pin.Free();
        }
    }
}
