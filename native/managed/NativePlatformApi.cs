using System.Collections.Immutable;
using System.Runtime.InteropServices;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Native.Interop;

internal static class NativePlatformApi
{
    static bool s_verified;

    /// <summary>The platform exports the managed windowing code calls.</summary>
    internal static ImmutableArray<string> Required { get; } =
    [
        nameof(khaoz_platform_window_create), nameof(khaoz_platform_window_destroy),
        nameof(khaoz_platform_pump), nameof(khaoz_platform_window_poll),
        nameof(khaoz_platform_window_metrics), nameof(khaoz_platform_window_native_handles),
        nameof(khaoz_platform_window_show), nameof(khaoz_platform_window_hide),
        nameof(khaoz_platform_window_focus), nameof(khaoz_platform_window_restore),
        nameof(khaoz_platform_window_set_position), nameof(khaoz_platform_window_set_size),
        nameof(khaoz_platform_window_set_bordered), nameof(khaoz_platform_window_set_fullscreen),
        nameof(khaoz_platform_window_set_capture), nameof(khaoz_platform_window_set_icon),
        nameof(khaoz_platform_window_gesture_status), nameof(khaoz_platform_window_detach_gestures),
        nameof(khaoz_platform_window_clipboard_read), nameof(khaoz_platform_window_clipboard_write),
        nameof(khaoz_platform_window_displays), nameof(khaoz_platform_window_display),
        nameof(khaoz_platform_message_box_show),
    ];

    internal static void Require()
    {
        if (s_verified) return;
        nint library = NativeLibraryGate.Require();
        foreach (string symbol in Required)
            if (!NativeLibrary.TryGetExport(library, symbol, out _))
                throw new NativeLibraryUnavailableException(
                    NativeLibraryGate.Probe() with { Status = NativeProbeStatus.MissingExport });
        s_verified = true;
    }
}
