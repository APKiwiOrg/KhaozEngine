using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    (int Width, int Height) _nativeSwapchainSize;
    bool _nativeDrawable;

    internal nint NativeWindowForTests => _nativeWindow;

    /// <summary>The system window a presentation backend borrows, on either host.</summary>
    internal GpuWindowHandle PresentationHandle => UsesNativeWindow ? GetNativeGpuHandle() : BuildHandle(SilkWindow);

    /// <summary>Services window events and presentation size as one turn of <see cref="Run(Action{Frame})"/> does.</summary>
    internal void ServiceWindow()
    {
        if (!UsesNativeWindow)
        {
            SilkWindow.DoEvents();
            _silkWindowChanged = true;
            FollowSilkEvents();
            return;
        }
        PumpNativeWindows();
        if (Exists) ServiceNativePresentation();
    }

    void ServiceNativePresentation()
    {
        var size = (_nativeMetrics.drawable_width, _nativeMetrics.drawable_height);
        bool returned = !_nativeDrawable;
        _nativeDrawable = !_minimized && size.drawable_width > 0 && size.drawable_height > 0;
        if (!_nativeDrawable) return;
        if (size != _nativeSwapchainSize)
        {
            _device.ResizeSwapchain((uint)size.drawable_width, (uint)size.drawable_height);
            _nativeSwapchainSize = size;
        }
        if (returned && _device is IGpuWindowHostResume host) host.ResumePresentation();
    }
}
