#if PACKED_GPU_REFUSALS
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using KhaozEngine.Gpu.Qualification;
using KhaozEngine.Gpu.Vulkan.Internal;

namespace KhaozEngine.Smoke.GpuStartup;

internal static class PackedStartupProbe
{
    internal static int Run(string scenario, string version, string path)
    {
        string? loader = Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER");
        string? icd = Environment.GetEnvironmentVariable("VK_DRIVER_FILES");
        if (OperatingSystem.IsWindows() && (loader is not null || icd is not null
            || Environment.GetEnvironmentVariable("VK_ICD_FILENAMES") is not null
            || Environment.GetEnvironmentVariable("VK_ADD_DRIVER_FILES") is not null))
            throw new InvalidOperationException("Windows refusal checks require unmodified system Vulkan discovery.");

        NativeModuleIdentity? image = scenario == "unsupported-rid" ? null : NativeModuleIdentity.Read();
        StartupReport? report = null;
        WarpControlReport? warp = null;
        if (scenario == "warp")
            warp = Program.OpenWarpControl();
        else
        {
            if (scenario == "unsupported-device")
                RejectAdapters(loader ?? throw new InvalidOperationException("The adapter rejection fixture is missing."));
            using var result = CandidateStartup.RegisterPinned().OpenHeadless();
            report = result.Report;
        }
        string? requirement = (report?.Refusal as VulkanStartupRefusal)?.MissingRequirement;
        var evidence = new StartupProbeEvidence(scenario, version, RuntimeInformation.RuntimeIdentifier,
            Environment.GetEnvironmentVariable("KE_PACKED_SESSION"), Environment.GetEnvironmentVariable("KE_PACKED_MANIFEST"),
            Environment.ProcessId, image, report, warp, loader, icd,
            requirement == VulkanSupportProbe.NoLoaderResolved, requirement == "A compatible Vulkan driver",
            VulkanSupportProbe.NoLoaderResolved);
        using var output = File.Create(path);
        JsonSerializer.Serialize(output, evidence, ProbeJson.Default.StartupProbeEvidence);
        return report?.Refusal is null ? 0 : 2;
    }

    static unsafe void RejectAdapters(string loader)
    {
        // The test loader consumes gpu_fixture_command::reject_adapters on the next instance in this process.
        nint module = NativeLibrary.Load(loader);
        var control = (delegate* unmanaged[Cdecl]<byte, void>)NativeLibrary.GetExport(module, "gpu_fixture_control");
        control(7);
    }
}

internal sealed record StartupProbeEvidence(string Scenario, string Version, string Rid, string? Session, string? Manifest,
    int Process, NativeModuleIdentity? Image, StartupReport? Report, WarpControlReport? Warp, string? Loader, string? Icd,
    bool MissingLoader, bool MissingDriver, string LoaderRequirement);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(StartupProbeEvidence))]
internal partial class ProbeJson : JsonSerializerContext;
#endif
