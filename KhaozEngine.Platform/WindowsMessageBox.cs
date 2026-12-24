using System.ComponentModel;
using System.Runtime.InteropServices;

namespace KhaozEngine.Platform;

/// <summary>The error box of Windows itself, for a process whose native library did not load.</summary>
internal static class WindowsMessageBox
{
    const uint IconError = 0x10, SetForeground = 0x10000;

    internal static void ShowError(string title, string text)
    {
        if (MessageBoxW(0, text, title, IconError | SetForeground) == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern int MessageBoxW(nint owner, string text, string title, uint type);
}
