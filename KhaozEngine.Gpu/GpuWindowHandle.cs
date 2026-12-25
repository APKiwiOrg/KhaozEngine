using System;

namespace KhaozEngine.Gpu
{
    /// <summary>
    /// The native windowing platform a <see cref="GpuWindowHandle"/> belongs to. Picks which platform swapchain
    /// surface <see cref="GpuDeviceContext.CreateForWindow(in GpuWindowHandle, uint, uint, bool)"/> builds. Cocoa/Win32 carry
    /// just the window handle; X11/Wayland also need the display pointer.
    /// </summary>
    public enum GpuWindowKind { Cocoa, Win32, X11, Wayland }

    /// <summary>A platform window handle for the swapchain, with the X11 or Wayland display, so the GPU layer needs no windowing package.</summary>
    public readonly struct GpuWindowHandle
    {
        /// <summary>The native windowing platform this handle belongs to.</summary>
        public GpuWindowKind Kind { get; }
        /// <summary>The native window handle (NSWindow / HWND / X11 Window / Wayland surface).</summary>
        public IntPtr Handle { get; }
        /// <summary>The native display pointer (X11 Display / Wayland wl_display); <see cref="IntPtr.Zero"/> for Cocoa/Win32.</summary>
        public IntPtr Display { get; }

        public GpuWindowHandle(GpuWindowKind kind, IntPtr handle, IntPtr display)
        {
            Kind = kind;
            Handle = handle;
            Display = display;
        }

        /// <summary>Convenience for the common Cocoa/Win32 case where no display pointer is needed.</summary>
        public GpuWindowHandle(GpuWindowKind kind, IntPtr handle)
            : this(kind, handle, IntPtr.Zero)
        {
        }
    }
}
