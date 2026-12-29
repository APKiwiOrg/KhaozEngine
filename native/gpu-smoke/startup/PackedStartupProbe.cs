#if PACKED_GPU_REFUSALS
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Qualification;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Windowing;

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
            warp = OpenWarpControl();
        else if (scenario is "presentation-refused" or "missing-driver-window")
        {
            using var result = CandidateStartup.RegisterPinned().OpenWindow(CreateWindow);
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

    static AppWindow CreateWindow()
        => new("GPU startup qualification", 128, 96, PresentMode.Immediate, FrameCap.Uncapped, focusOnLaunch: false);

    // A Windows session with a working graphics stack can create a WARP device, so a Vulkan refusal in the same
    // session is about Vulkan. The engine has no Direct3D, so the probe calls the system API itself.
    static unsafe WarpControlReport OpenWarpControl()
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("The WARP control requires Windows.");

        const int warpDriver = 5;
        const uint sdkVersion = 7;
        var library = NativeLibrary.Load("d3d11.dll", typeof(PackedStartupProbe).Assembly, DllImportSearchPath.System32);
        var create = (delegate* unmanaged[Stdcall]<nint, int, nint, uint, nint, uint, uint, nint*, nint, nint, int>)
            NativeLibrary.GetExport(library, "D3D11CreateDevice");
        nint device = 0, dxgiDevice = 0, adapter = 0;
        Marshal.ThrowExceptionForHR(create(0, warpDriver, 0, 0, 0, 0, sdkVersion, &device, 0, 0));
        try
        {
            var dxgiDeviceId = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, in dxgiDeviceId, out dxgiDevice));
            // IDXGIDevice::GetAdapter and IDXGIAdapter::GetDesc by vtable slot. DXGI_ADAPTER_DESC starts with
            // WCHAR Description[128], VendorId, DeviceId and is smaller than the buffer.
            var getAdapter = (delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(nint**)dxgiDevice)[7];
            Marshal.ThrowExceptionForHR(getAdapter(dxgiDevice, &adapter));
            var getDescription = (delegate* unmanaged[Stdcall]<nint, char*, int>)(*(nint**)adapter)[8];
            char* description = stackalloc char[256];
            Marshal.ThrowExceptionForHR(getDescription(adapter, description));
            uint vendor = *(uint*)(description + 128), model = *(uint*)(description + 130);
            return new WarpControlReport(new string(description), Software: vendor == 0x1414 && model == 0x8c);
        }
        finally
        {
            if (adapter != 0) Marshal.Release(adapter);
            if (dxgiDevice != 0) Marshal.Release(dxgiDevice);
            Marshal.Release(device);
        }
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

internal sealed record WarpControlReport(string Adapter, bool Software);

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
