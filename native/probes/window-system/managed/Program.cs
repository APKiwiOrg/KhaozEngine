using System;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Probes.WindowSystem;
using KhaozEngine.Render3D;
using KhaozEngine.Windowing;

namespace KhaozEngine.Probes.VulkanWindow;

static class Program
{
    static int Main(string[] args)
    {
        if (args is ["cpp", "X11" or "Wayland" or "Win32", var path, "--scene", "managed" or "native"])
        {
            ConfigureLog();
            return SceneSmoke.Run(args[1], path, args[4] == "native" ? RendererKind.Native : RendererKind.Managed);
        }

        bool physical = args is [_, _, _, "--physical"];
        bool presentIdle = args is ["cpp", _, _, "--present-idle"];
        if ((!physical && !presentIdle && args.Length != 3) || args.Length < 3 || args[0] is not ("managed" or "cpp")
            || args[1] is not ("X11" or "Wayland" or "Win32"))
        {
            Console.Error.WriteLine("Usage: VulkanWindowSmoke managed|cpp X11|Wayland|Win32 RECEIPT [--physical|--present-idle]");
            Console.Error.WriteLine("       VulkanWindowSmoke cpp X11|Wayland|Win32 RECEIPT --scene managed|native");
            return 2;
        }
        ConfigureLog();
        var receipt = new SmokeReceipt(args[0]);
        bool minimize = args[1] == "Win32";
        receipt.Minimize = minimize ? "pending" : "unavailable-in-session";
        WindowSmoke? smoke = null;
        string operation = "open";
        try
        {
            SmokeClose close = new WindowSession(args[0], args[1], receipt).Run(Open, Exercise,
                () => operation == "close" ? operation : smoke?.Operation ?? operation);
            receipt.Error = close.Error;
            receipt.CleanupError = close.CleanupError;
            receipt.DeviceLoss = close.DeviceLoss;
            return close.ExitCode != 0 || physical || presentIdle || receipt.WindowHost != "sdl" ? close.ExitCode : RunSuccessor();
        }
        finally { ReceiptFile.Save(args[2], receipt); }

        AppWindow Open()
        {
            Console.WriteLine("operation=open");
            receipt.LoadedNative = NativeImage.Read();
            if (args[0] == "cpp")
                KhaozEngineVulkan.Register();
            else
                GpuBackendProviders.Register(GpuBackendKind.VulkanNative, KhaozEngineVulkan.CreateControl());
            return OpenWindow();
        }

        AppWindow OpenWindow() => new("Vulkan window qualification", 320, 240, PresentMode.Vsync,
            FrameCap.Hz(physical ? 240 : 60), GpuBackendKind.VulkanNative);

        IGpuFence? Exercise(AppWindow window)
        {
            ReceiptFile.Save(args[2], receipt);
            if (physical)
            {
                operation = "physical-window";
                Console.WriteLine("operation=physical-window");
                new PhysicalWindowSmoke(window).Run();
                operation = "close";
                Console.WriteLine("operation=close");
                ReceiptFile.Save(args[2], receipt);
                return null;
            }
            if (presentIdle)
            {
                new PresentIdleSmoke(window, receipt.PresentIdle = [], Begin).Run();
                Begin("close");
                ReceiptFile.Save(args[2], receipt);
                return null;
            }
            smoke = WindowSmoke.Transitions(window, receipt, minimize);
            var work = smoke.Run();
            operation = "close";
            // The SDL window has to close while its work runs, so that receipt is written after the close.
            if (work is null) ReceiptFile.Save(args[2], receipt);
            return work;
        }

        void Begin(string phase)
        {
            operation = phase;
            Console.WriteLine($"operation={phase}");
        }

        int RunSuccessor()
        {
            ReceiptFile.Save(args[2], receipt);
            Console.WriteLine("operation=successor");
            receipt.Successor = new WindowRecord();
            SmokeClose close = new WindowSession(args[0], args[1], receipt.Successor).Run(OpenWindow,
                window => WindowSmoke.Successor(window, receipt).Run(), () => "successor");
            receipt.Error = close.Error is { } error ? error with { Operation = "successor" } : null;
            receipt.CleanupError = close.CleanupError;
            receipt.DeviceLoss = close.DeviceLoss;
            return close.ExitCode;
        }
    }

    static void ConfigureLog()
    {
        var logger = new LoggerOptions { Synchronous = true, MinimumLevel = LogLevel.Warn };
        logger.Sinks.Add(new ConsoleSink());
        Log.Configure(logger);
    }
}
