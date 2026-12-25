using System.ComponentModel;
using System.Runtime.InteropServices;

namespace KhaozEngine.Windowing;

/// <summary>The frame a Win32 window shows.</summary>
internal static partial class WindowsWindowFrame
{
    internal static WindowBorderTarget Read(nint window)
    {
        if (!GetWindowRect(window, out var outer) || !GetClientRect(window, out var client)) throw new Win32Exception();
        bool framed = outer.Right - outer.Left > client.Right || outer.Bottom - outer.Top > client.Bottom;
        return framed ? WindowBorderTarget.Resizable : WindowBorderTarget.Hidden;
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly struct Rect
    {
        internal readonly int Left, Top, Right, Bottom;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out Rect bounds);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint window, out Rect bounds);
}
