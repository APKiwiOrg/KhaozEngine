using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Probes.WindowSystem;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Windowing;

namespace KhaozEngine.Probes.VulkanWindow;

static class SceneSmoke
{
    internal static int Run(string kind, string path, RendererKind renderer)
    {
        var receipt = new SceneSmokeReceipt(renderer);
        Environment.SetEnvironmentVariable("KE_RENDERER", renderer.ToString());
        var options = WindowSceneGame.Options();
        options.GraphicsBackendPreference = GpuBackendKind.VulkanNative;
        string operation = "open";
        VulkanSceneGame? game = null;
        try
        {
            var session = new WindowSession("cpp", kind, receipt);
            var close = session.Run(Open, Exercise, () => operation, Release);
            receipt.Error = close.Error;
            receipt.CleanupError = close.CleanupError;
            receipt.DeviceLoss = close.DeviceLoss;
            return close.ExitCode;
        }
        finally { ReceiptFile.Save(path, receipt); }

        AppWindow Open()
        {
            Console.WriteLine("operation=open");
            receipt.LoadedNative = NativeImage.Read();
            KhaozEngineVulkan.Register();
            return new AppWindow(options.Title, options.Width, options.Height, options.PresentMode,
                FrameCap.Hz(options.FrameCapHz), options.GraphicsBackendPreference);
        }

        IGpuFence? Exercise(AppWindow window)
        {
            operation = "scene-setup";
            Console.WriteLine($"operation={operation}");
            ReceiptFile.Save(path, receipt);
            options.WindowFactory = _ => window;
            game = new VulkanSceneGame(options, renderer, receipt, path);
            operation = "scene";
            Console.WriteLine($"operation={operation}");
            game.Run();
            game.ObservePresent();
            operation = "close";
            return null;
        }

        void Release(AppWindow window)
        {
            Console.WriteLine("operation=close");
            if (game is not null) game.Dispose();
            else window.Dispose();
            if (!window.IsDisposed)
                throw new InvalidOperationException("The game did not close its window.");
        }
    }
}
