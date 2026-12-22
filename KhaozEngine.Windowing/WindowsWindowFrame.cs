using System.ComponentModel;
using System.Runtime.InteropServices;

namespace KhaozEngine.Windowing;

/// <summary>The maximized state and the frame a Win32 window shows.</summary>
internal readonly partial record struct WindowsWindowFrame(bool Maximized, WindowBorderTarget Border)
{
    internal static WindowsWindowFrame Read(nint window)
    {
        if (!GetWindowRect(window, out var outer) || !GetClientRect(window, out var client)) throw new Win32Exception();
        // SDL keeps WS_CAPTION on a borderless window and removes the frame in WM_NCCALCSIZE, so the style cannot tell.
        bool framed = outer.Right - outer.Left > client.Right || outer.Bottom - outer.Top > client.Bottom;
        return new(IsZoomed(window) != 0, framed ? WindowBorderTarget.Resizable : WindowBorderTarget.Hidden);
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly struct Rect
    {
        internal readonly int Left, Top, Right, Bottom;
    }

    [LibraryImport("user32.dll")]
    private static partial int IsZoomed(nint window);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out Rect bounds);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint window, out Rect bounds);
}
