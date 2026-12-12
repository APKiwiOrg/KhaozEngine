using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Metal.Internal.ObjC;
using KhaozEngine.Probes.WindowSystem;

namespace KhaozEngine.Probes.MetalWindow;

sealed class SmokeReceipt(string provider, string scenario)
{
    public string Os { get; } = RuntimeInformation.OSDescription;
    public string Architecture { get; } = RuntimeInformation.ProcessArchitecture.ToString();
    public string Provider { get; } = provider;
    public string Scenario { get; } = scenario;
    public string? ActualProvider { get; set; }
    public string? Gpu { get; set; }
    public ulong RegistryId { get; set; }
    public NativeImage? LoadedNative { get; set; }
    public string? DebugSetting { get; } = Environment.GetEnvironmentVariable("MTL_DEBUG_LAYER");
    public string? DeviceClass { get; set; }
    public bool DebugDevice { get; set; }
    public bool Passed { get; set; }
    public string Stage { get; set; } = "startup";
    public string? Error { get; set; }
    public string? BackingTransition { get; set; }
    public CocoaDrawableState? LastObservedDrawable { get; set; }
    public List<FrameObservation> Frames { get; } = [];
    public List<object> Close { get; } = [];
}

static class Program
{
    static int Main(string[] args)
    {
        if (args is not ["cpp" or "managed", "retina-resize" or "in-flight-close", { Length: > 0 }])
        {
            Console.Error.WriteLine("Usage: MetalWindowSmoke cpp|managed retina-resize|in-flight-close RECEIPT_DIRECTORY");
            return 2;
        }
        if (!OperatingSystem.IsMacOS())
        {
            Console.Error.WriteLine("The Metal window smoke requires physical macOS.");
            return 2;
        }
        return Run(args[0], args[1], args[2]);
    }

    [SupportedOSPlatform("macos")]
    static int Run(string provider, string scenario, string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"metal-{provider}-{scenario}.json");
        var receipt = new SmokeReceipt(provider, scenario);
        ReceiptFile.Save(path, receipt);
        using var timeout = new Timer(_ =>
        {
            Console.Error.WriteLine($"The Metal window smoke stalled. See the last checkpoint in {path}.");
            Environment.Exit(1);
        }, null, TimeSpan.FromSeconds(90), Timeout.InfiniteTimeSpan);
        try
        {
            using var pool = ObjCAutoreleasePool.Enter();
            MetalWindow.Require(receipt.DebugSetting == "1", "MTL_DEBUG_LAYER=1 must be armed before launch.");
            MetalWindow.Require(Environment.GetEnvironmentVariable("KE_WINDOW_PROVIDER") == "silk",
                "Select the stock Silk window with KE_WINDOW_PROVIDER=silk.");
            receipt.LoadedNative = NativeImage.Read();
            if (provider == "cpp")
                GpuBackendProviders.Register(GpuBackendKind.MetalNative, new CppMetalProvider());
            else
                KhaozEngineMetal.Register();

            var smoke = new MetalWindowScenarios(receipt, stage =>
            {
                receipt.Stage = stage;
                ReceiptFile.Save(path, receipt);
            });
            if (scenario == "retina-resize") smoke.RetinaResize();
            else smoke.InFlightClose();
            receipt.Stage = "complete";
            receipt.Passed = true;
            return 0;
        }
        catch (Exception error)
        {
            receipt.Error = error.ToString();
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            ReceiptFile.Save(path, receipt);
            Console.WriteLine(path);
        }
    }
}
