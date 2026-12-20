#if PACKED_GPU_REFUSALS
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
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
        var presentation = scenario is "presentation-headless" or "presentation-refused"
            ? PresentationProfile.Read() : null;
        StartupReport? report = null;
        WarpControlReport? warp = null;
        if (scenario == "warp")
            warp = Program.OpenWarpControl();
        else if (scenario == "presentation-refused")
        {
            using var result = CandidateStartup.RegisterPinned().OpenWindow(Program.CreateWindow);
            report = result.Report;
        }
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
            VulkanSupportProbe.NoLoaderResolved, presentation);
        using var output = File.Create(path);
        JsonSerializer.Serialize(output, evidence, ProbeJson.Default.StartupProbeEvidence);
        if (report?.Refusal is not null) return 2;
        return warp is not null || report?.Started?.Validation.MeetsRequest == true ? 0 : 1;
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
    bool MissingLoader, bool MissingDriver, string LoaderRequirement, PresentationProfile? Presentation);

internal sealed record PresentationProfile(string Display, string SessionType, string Provider, string DenyPresent,
    string LoaderSha256, string IcdSha256, string DriverSha256)
{
    internal static PresentationProfile Read()
        => new(Required("DISPLAY"), Required("XDG_SESSION_TYPE"), Required("KE_WINDOW_PROVIDER"),
            Required("KE_GPU_FIXTURE_NO_PRESENT_QUEUE"), Digest("KHAOZ_NATIVE_VULKAN_LOADER"),
            Digest("VK_DRIVER_FILES"), Digest("KE_PACKED_WINDOW_DRIVER"));

    static string Required(string variable)
        => Environment.GetEnvironmentVariable(variable) ?? throw new InvalidOperationException($"Missing {variable}.");

    static string Digest(string variable)
    {
        using var file = File.OpenRead(Required(variable));
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(StartupProbeEvidence))]
internal partial class ProbeJson : JsonSerializerContext;
#endif
