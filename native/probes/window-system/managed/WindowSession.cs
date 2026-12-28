using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Probes.WindowSystem;
using KhaozEngine.Windowing;

namespace KhaozEngine.Probes.VulkanWindow;

/// <summary>Opens, exercises and closes one window, and records what it reported.</summary>
sealed class WindowSession(string provider, string kind, WindowRecord record)
{
    VulkanValidationPump? _pump;
    bool _layer;

    internal SmokeClose Run(Func<AppWindow> open, Func<AppWindow, IGpuFence?> exercise, Func<string> operation,
        Action<AppWindow>? release = null)
    {
        var observed = new ConcurrentBag<VulkanValidationPump>();
        VulkanValidationPump.TestPumps = observed;
        nint token = 0;
        bool? finished = null;
        long started = 0;
        try
        {
            SmokeClose close = SmokeRun.Run(open, window =>
            {
                token = window.NativeWindowForTests;
                Identify(window, observed);
                if (exercise(window) is not { } work) return;
                // SmokeRun disposes the window next, so nothing may follow this read.
                finished = work.Signaled;
                started = Stopwatch.GetTimestamp();
            }, operation, () => _pump?.TestClosed == true, release);
            if (finished is { } early)
                record.ClosingWork = new(early, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            record.Closed = close.Closed;
            if (token != 0) record.WindowGone = PlatformWindow.IsGone(token);
            return close;
        }
        finally
        {
            record.Validation = new
            {
                mode = _pump?.Mode.ToString(),
                layer = _layer ? VulkanValidation.LayerName : null,
                closed = _pump?.TestClosed ?? false,
                errors = _pump?.ErrorCount
            };
        }
    }

    void Identify(AppWindow window, ConcurrentBag<VulkanValidationPump> observed)
    {
        record.WindowKind = window.WindowHandleKind.ToString();
        record.WindowHandleTag = (int)window.WindowHandleKind;
        record.Pinned = window.BackendSelection.WasPinnedByEnvironment && window.Backend == GpuBackendKind.VulkanNative;
        switch (window.GpuDevice)
        {
            case VulkanGpuDevice managed:
                record.ActualProvider = "managed";
                _layer = managed.EnabledValidationPump is not null;
                break;
            case CppGpuWindowDevice cpp:
                record.ActualProvider = "cpp";
                _layer = cpp.ValidationState.Armed;
                break;
        }
        _pump = observed.SingleOrDefault(p => p.TestPurpose == VulkanTestPurpose.Suite);
        record.WindowHost = PlatformWindow.Host(window);
        record.WindowRoute = PlatformWindow.Route(window);
        if (record is SmokeReceipt receipt) DeviceFacts.Read(window, receipt);
        if (!record.Pinned || provider != record.ActualProvider || record.WindowKind != kind)
            throw new InvalidOperationException("The requested provider and actual window route disagreed.");
    }
}
