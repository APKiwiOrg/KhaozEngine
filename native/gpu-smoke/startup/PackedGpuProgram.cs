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
        if (args is not ["headless" or "wrong-provider", _, _])
        {
            Console.Error.WriteLine("Usage: KhaozEngine.Gpu.Qualification headless|wrong-provider VERSION REPORT.json");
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

        StartupReport report;
        IGpuDevice? exercisedDevice = null;
        PackedGpuWork? gpu = null;
        PackedWindowsVulkan? windowsVulkan = null;
        using (var result = startup.OpenHeadless())
        {
            report = result.Report;
            if (result.Host is { } context && report.Started is { } started)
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

        using var receipt = File.Create(args[2]);
        var evidence = new PackedRuntimeEvidence(args[1], RuntimeInformation.ProcessArchitecture.ToString(),
            RuntimeFeature.IsDynamicCodeSupported, Environment.OSVersion.VersionString, gpu, windowsVulkan,
            Disposed: exercisedDevice is not null);
        JsonSerializer.Serialize(receipt, new PackedGpuReceipt(report.Schema, report.Pin, report.Backend,
            report.RuntimeMode, report.Started, report.Refusal, evidence), PackedGpuJson.Default.PackedGpuReceipt);
        return report.Started is null ? 2 : report.Started.Validation.MeetsRequest ? 0 : 1;
    }
}

internal sealed record PackedGpuReceipt(int Schema, string Pin, GpuBackendKind Backend, StartupRuntimeMode RuntimeMode,
    StartupSuccess? Started, StartupRefusal? Refusal, PackedRuntimeEvidence Packed);

internal sealed record PackedRuntimeEvidence(string PackageVersion, string Architecture, bool DynamicCodeSupported,
    string Os, PackedGpuWork? Gpu, PackedWindowsVulkan? WindowsVulkan, bool Disposed);

internal sealed record PackedProviderRefusal(StartupProviderRefusal Reason, string Pin, string ExpectedProvider, string ActualProvider);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(PackedGpuReceipt))]
[JsonSerializable(typeof(PackedProviderRefusal))]
internal partial class PackedGpuJson : JsonSerializerContext;
#endif
