using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    (int Width, int Height) _nativeSwapchainSize;
    bool _nativeDrawable;

    internal nint NativeWindowForTests => _nativeWindow;

    internal void ServiceNativeWindowForTests()
    {
        PumpNativeWindows();
        ServiceNativePresentation();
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
