using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;

namespace KhaozEngine.Gpu.TestKit;

internal static class VulkanSuiteObservation
{
    internal const string DirectoryVariable = "KE_VULKAN_SUITE_EVIDENCE";
    internal static string? EvidenceDirectory { get; } = Environment.GetEnvironmentVariable(DirectoryVariable);
    static readonly Lazy<bool> Observation = new(Observe);

    internal static void Start()
    {
        if (!string.IsNullOrEmpty(EvidenceDirectory)) _ = Observation.Value;
    }

    static bool Observe()
    {
        string directory = EvidenceDirectory!;
        Directory.CreateDirectory(directory);
        if (!Log.IsConfigured)
        {
            var options = new LoggerOptions { Synchronous = true, MinimumLevel = LogLevel.Warn };
            options.Sinks.Add(new ConsoleSink(useStdErrForErrors: false));
            Log.Configure(options);
        }
        var proof = Read();
        File.WriteAllText(Path.Combine(directory, $"device-{Environment.ProcessId}.json"), JsonSerializer.Serialize(proof));
        VulkanSuiteRefusals.Start(directory);
        return true;
    }

    internal static DeviceProof Read()
    {
        GpuBackendProviders.TryGet(GpuBackendKind.VulkanNative, out var provider);
        IGpuDevice device;
        VulkanValidationPump? pump = null;
        bool armed;
        bool software;
        using (var context = GpuDeviceContext.CreateHeadless())
        {
            device = context.GpuDevice;
            armed = device switch
            {
                CppGpuDevice candidate => candidate.ValidationState.Armed,
                VulkanGpuDevice control => (pump = control.EnabledValidationPump) is not null,
                _ => false,
            };
            software = device.Diagnostics.SoftwareAdapter == true;
        }

        var capabilities = device.Capabilities;
        return new DeviceProof(provider?.GetType().Name, device.GetType().Name, capabilities.DeviceName,
            software, armed, device is CppGpuDevice cpp ? cpp.ValidationState.Errors : (uint)(pump?.ErrorCount ?? 0),
            capabilities.SupportsCompletionFences, (capabilities.SupportedMsaaSampleCounts & GpuSampleCounts.Four) != 0,
            device is CppGpuDevice ? NativeDigest() : null);
    }

    static string NativeDigest()
    {
        string rid = RuntimeInformation.RuntimeIdentifier;
        string file = OperatingSystem.IsMacOS() ? "libkhaoz_native.dylib"
            : OperatingSystem.IsWindows() ? "khaoz_native.dll" : "libkhaoz_native.so";
        using var library = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", file));
        return Convert.ToHexStringLower(SHA256.HashData(library));
    }

    internal sealed record DeviceProof(string? Provider, string Device, string Adapter, bool Software,
        bool Armed, uint Errors, bool CompletionFences, bool MsaaFour, string? NativeSha256);
}
