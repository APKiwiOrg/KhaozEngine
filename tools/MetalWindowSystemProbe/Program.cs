using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Primitives;

internal static partial class Program
{
    const string Cocoa = "cocoa_probe";
    const int MaxFrames = 4;

    static int Main()
    {
        Console.WriteLine("provider=control nativeEngineAbi=unused");
        bool session = ProbeSessionAvailable();
        bool display = ProbeDisplayActive();
        Console.WriteLine($"sessionAvailable={session} displayActive={display}");

        try
        {
            Require(session && display, "runner-session");
            GpuBackendProviders.Register(GpuBackendKind.MetalNative, KhaozEngineMetal.CreateControl());
            ExerciseWindow(1);
            ExerciseWindow(2);
            Console.WriteLine("profile=observed");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"profile=unqualified {error}");
            return 1;
        }
    }

    static void ExerciseWindow(int cycle)
    {
        Console.WriteLine($"cycle={cycle} stage=create-window");
        nint window = ProbeOpenWindow();
        Require(window != 0, "create-window");
        try
        {
            Console.WriteLine("stage=attach-layer");
            Require(ProbeInstallLayer(window), "attach-layer");
            ProbePump();
            Console.WriteLine("stage=open-managed-control");
            var context = GpuDeviceContext.CreateForWindow(new(GpuWindowKind.Cocoa, window),
                160u, 120u, false, GpuBackendKind.MetalNative);
            try
            {
                var device = context.GpuDevice;
                string? deviceClass = Marshal.PtrToStringUTF8(ProbeDeviceClass(window));
                ulong registryId = ProbeDeviceId(window);
                Console.WriteLine($"device={device.Capabilities.DeviceName} class={deviceClass} registryId={registryId:x}");
                Require(registryId != 0 && deviceClass?.Contains("Debug", StringComparison.Ordinal) == true,
                    "metal-debug-device");
                ClearAndPresent(window, device);
            }
            finally
            {
                Console.WriteLine("stage=dispose-device");
                context.Dispose();
            }
        }
        finally
        {
            Console.WriteLine("stage=close-window");
            ProbeCloseWindow(window);
            Console.WriteLine("stage=window-closed");
        }
    }

    static void ClearAndPresent(nint window, IGpuDevice device)
    {
        var framebuffer = device.SwapchainFramebuffer ?? throw new InvalidOperationException("framebuffer");
        uint width = framebuffer.Width;
        uint height = framebuffer.Height;
        Require(width > 0 && height > 0, "framebuffer-extent");
        GpuPixelFormat format = framebuffer.Outputs.Colour[0];
        Require(format is GpuPixelFormat.B8G8R8A8UNorm or GpuPixelFormat.R8G8B8A8UNorm, "framebuffer-format");
        var capture = (IGpuSwapchainCapture)device;
        Console.WriteLine("stage=enable-drawable-copy");
        capture.SwapchainCopySourceRequested = true;

        using var staging = device.Factory.CreateTexture(
            GpuTextureDescription.Texture2D(width, height, format, GpuTextureUsage.Staging));
        using var commands = device.Factory.CreateCommandList();
        ProbeLogWindowState(window);
        for (int frame = 1; frame <= MaxFrames; frame++)
        {
            commands.Begin();
            Console.WriteLine($"stage=acquire-drawable frame={frame} pixels={width}x{height} format={format}");
            commands.SetFramebuffer(framebuffer);
            commands.ClearColorTarget(0, Color.FromBytes(255, 0, 255, 255));
            bool copyable = capture.SwapchainCopyable;
            if (copyable) capture.CopySwapchainColor(commands, staging);
            commands.End();
            device.Submit(commands);

            bool presented = PresentAndObserve(window, device, frame);
            if (!presented || !copyable) continue;

            Console.WriteLine("stage=readback");
            device.WaitForIdle();
            Require(CentrePixel(device, staging, width, height) == unchecked((int)0xffff00ffu), "readback-color");
            Console.WriteLine("readback=ff00ffff");
            return;
        }
        throw new InvalidOperationException("present-copyable-drawable");
    }

    static bool PresentAndObserve(nint window, IGpuDevice device, int frame)
    {
        nint receipt = ProbeWatchDrawable(window);
        try
        {
            Console.WriteLine($"stage=schedule-present frame={frame}");
            device.Present();
            if (receipt == 0)
            {
                ProbePump();
                Console.WriteLine($"frame={frame} drawableId=none handler=not-called");
                return false;
            }

            ulong expectedId = ProbeDrawableId(receipt);
            Console.WriteLine($"stage=wait-presented frame={frame} drawableId={expectedId}");
            var wait = Stopwatch.StartNew();
            do
            {
                ProbePump();
                if (ProbeTryReadPresentation(receipt, out ulong actualId, out double time))
                {
                    string handler = time > 0 ? "called-with-time" : "called-with-zero";
                    Console.WriteLine(FormattableString.Invariant(
                        $"frame={frame} drawableId={expectedId} reportedDrawableId={actualId} handler={handler} presentedTime={time:R}"));
                    Require(actualId == expectedId, "presented-drawable-id");
                    return time > 0;
                }
            }
            while (wait.Elapsed < TimeSpan.FromSeconds(1));

            Console.WriteLine($"frame={frame} drawableId={expectedId} handler=not-called");
            return false;
        }
        finally
        {
            if (receipt != 0) ProbeReleaseReceipt(receipt);
        }
    }

    static int CentrePixel(IGpuDevice device, IGpuTexture staging, uint width, uint height)
    {
        MappedData map = device.Map(staging, GpuMapMode.Read);
        try
        {
            return Marshal.ReadInt32(map.Data, checked((int)(height / 2 * map.RowPitch + width / 2 * 4)));
        }
        finally
        {
            device.Unmap(staging);
        }
    }

    static void Require(bool observed, string operation)
    {
        if (!observed) throw new InvalidOperationException(operation);
    }

    [LibraryImport(Cocoa, EntryPoint = "probe_display_active")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool ProbeDisplayActive();

    [LibraryImport(Cocoa, EntryPoint = "probe_session_available")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool ProbeSessionAvailable();

    [LibraryImport(Cocoa, EntryPoint = "probe_open_window")]
    private static partial nint ProbeOpenWindow();

    [LibraryImport(Cocoa, EntryPoint = "probe_install_layer")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool ProbeInstallLayer(nint window);

    [LibraryImport(Cocoa, EntryPoint = "probe_device_id")]
    private static partial ulong ProbeDeviceId(nint window);

    [LibraryImport(Cocoa, EntryPoint = "probe_device_class")]
    private static partial nint ProbeDeviceClass(nint window);

    [LibraryImport(Cocoa, EntryPoint = "probe_log_window_state")]
    private static partial void ProbeLogWindowState(nint window);

    [LibraryImport(Cocoa, EntryPoint = "probe_pump")]
    private static partial void ProbePump();

    [LibraryImport(Cocoa, EntryPoint = "probe_watch_drawable")]
    private static partial nint ProbeWatchDrawable(nint window);

    [LibraryImport(Cocoa, EntryPoint = "probe_drawable_id")]
    private static partial ulong ProbeDrawableId(nint receipt);

    [LibraryImport(Cocoa, EntryPoint = "probe_try_read_presentation")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool ProbeTryReadPresentation(nint receipt, out ulong drawableId, out double presentedTime);

    [LibraryImport(Cocoa, EntryPoint = "probe_release_receipt")]
    private static partial void ProbeReleaseReceipt(nint receipt);

    [LibraryImport(Cocoa, EntryPoint = "probe_close_window")]
    private static partial void ProbeCloseWindow(nint window);
}
