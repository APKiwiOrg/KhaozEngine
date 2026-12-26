using System;
using System.Runtime.InteropServices;
using System.Text;
using KhaozEngine.Native.Interop;
using KhaozEngine.Platform;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Windowing;

/// <summary>Shows an error box of the operating system, whichever window host the game uses and without a window.</summary>
internal static class SystemMessageBox
{
    internal static void ShowError(string title, string text) =>
        ShowError(title, text, OperatingSystem.IsWindows() ? WindowsMessageBox.ShowError : null);

    /// <summary>Uses <paramref name="withoutLibrary"/> when the native library, and SDL with it, did not load.</summary>
    internal static unsafe void ShowError(string title, string text, Action<string, string>? withoutLibrary)
    {
        try
        {
            NativePlatformApi.Require();
        }
        catch (NativeLibraryUnavailableException) when (withoutLibrary is not null)
        {
            withoutLibrary(title, text);
            return;
        }

        fixed (byte* titleBytes = Encoding.UTF8.GetBytes(title + '\0'))
        fixed (byte* textBytes = Encoding.UTF8.GetBytes(text + '\0'))
        {
            khaoz_platform_result result;
            if (khaoz_platform_message_box_show((sbyte*)titleBytes, (sbyte*)textBytes, &result) == (int)khaoz_status_code.KHAOZ_OK)
                return;

            sbyte* detail = stackalloc sbyte[512];
            khaoz_last_error_message(detail, 512);
            throw new InvalidOperationException(
                $"The system showed no message box ({(khaoz_platform_reason)result.reason}). {Marshal.PtrToStringUTF8((nint)detail)}");
        }
    }
}
