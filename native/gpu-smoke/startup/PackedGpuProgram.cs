#if PACKED_GPU_SMOKE
using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Qualification;

namespace KhaozEngine.Smoke.GpuStartup;

internal static class PackedGpuProgram
{
    static int Main(string[] args)
    {
#if PACKED_GPU_REFUSALS
        if (args is ["probe", var scenario, var probeVersion, var output])
            return PackedStartupProbe.Run(scenario, probeVersion, output);
#endif
#if PACKED_GPU_WINDOW
        if (args is ["window", var version, var path])
            return PackedWindowProgram.Run(version, path);
        if (args is ["stock-window", var stockWindowVersion, var stockWindowPath])
            return PackedStockWindow.Run(stockWindowVersion, stockWindowPath);
#endif
#if !PACKED_GPU_WITHOUT_STOCK
        if (args is ["stock", var stockVersion, var stockPath])
            return Exercise(StockStartup.OpenHeadless(), stockVersion, stockPath);
#endif
        if (args is not ["headless" or "wrong-provider", _, _])
        {
            Console.Error.WriteLine("Usage: KhaozEngine.Gpu.Qualification headless|wrong-provider"
#if !PACKED_GPU_WITHOUT_STOCK
                + "|stock"
#endif
#if PACKED_GPU_WINDOW
                + "|window|stock-window"
#endif
                + " VERSION REPORT.json");
            return 1;
        }

        if (args[0] == "wrong-provider")
            GpuBackendProviders.Register(GpuBackendSelector.Resolve().Backend, new PackedMismatchProvider());

        var startup = CandidateStartup.RegisterPinned();
        try
        {
            startup.RequireRegisteredProvider();
        }
        catch (StartupProviderMismatchException error)
        {
            using var file = File.Create(args[2]);
            var refusal = new PackedProviderRefusal(error.Reason, error.Pin, error.ExpectedProvider, error.ActualProvider);
            JsonSerializer.Serialize(file, refusal, PackedGpuJson.Default.PackedProviderRefusal);
            return 2;
        }

        return Exercise(startup.OpenHeadless(), args[1], args[2]);
    }

    static int Exercise(StartupResult<GpuDeviceContext> startup, string version, string path)
    {
        var report = startup.Report;
        IGpuDevice? exercisedDevice = null;
        PackedGpuWork? gpu = null;
        PackedWindowsVulkan? windowsVulkan = null;
        using (startup)
        {
            if (startup.Host is { } context && report.Started is { } started)
            {
                exercisedDevice = context.GpuDevice;
                gpu = PackedGpuOperations.Run(exercisedDevice);
                var validation = StartupValidation.Read(exercisedDevice);
                report = report with { Started = started with { Validation = validation } };
                if (OperatingSystem.IsWindows())
                    windowsVulkan = PackedWindowsVulkan.Read(validation.ApiArmed);
            }
        }
        if (exercisedDevice is not null && report.Started is { } finished)
            report = report with { Started = finished with { Validation = finished.Validation.AfterClose(exercisedDevice) } };

        Write(path, report, PackedRuntimeEvidence.Read(version, gpu, windowsVulkan, exercisedDevice is not null));
        return report.Started is null ? 2 : report.Started.Validation.MeetsRequest ? 0 : 1;
    }

    internal static void Write(string path, StartupReport report, PackedRuntimeEvidence evidence)
    {
        using var receipt = File.Create(path);
        JsonSerializer.Serialize(receipt, new PackedGpuReceipt(report.Schema, report.Pin, report.Backend,
            report.RuntimeMode, report.Started, report.Refusal, evidence), PackedGpuJson.Default.PackedGpuReceipt);
    }
}

internal sealed record PackedGpuReceipt(int Schema, string? Pin, GpuBackendKind Backend, StartupRuntimeMode RuntimeMode,
    StartupSuccess? Started, StartupRefusal? Refusal, PackedRuntimeEvidence Packed);

internal sealed partial record PackedRuntimeEvidence(string PackageVersion, string Architecture, bool DynamicCodeSupported,
    string Os, PackedGpuWork? Gpu, PackedWindowsVulkan? WindowsVulkan, bool Disposed)
{
    internal static PackedRuntimeEvidence Read(string version, PackedGpuWork? gpu, PackedWindowsVulkan? windowsVulkan,
        bool disposed) => new(version, RuntimeInformation.ProcessArchitecture.ToString(),
            RuntimeFeature.IsDynamicCodeSupported, Environment.OSVersion.VersionString, gpu, windowsVulkan, disposed);
}

internal sealed record PackedProviderRefusal(StartupProviderRefusal Reason, string Pin, string ExpectedProvider, string ActualProvider);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(PackedGpuReceipt))]
[JsonSerializable(typeof(PackedProviderRefusal))]
internal partial class PackedGpuJson : JsonSerializerContext;
#endif
