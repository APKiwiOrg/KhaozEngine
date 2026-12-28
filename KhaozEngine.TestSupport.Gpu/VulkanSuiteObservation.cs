using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;

namespace KhaozEngine.Tests.Gpu;

internal static class VulkanSuiteObservation
{
    internal const string DirectoryVariable = "KE_VULKAN_SUITE_EVIDENCE";
    internal static string? EvidenceDirectory { get; } = Environment.GetEnvironmentVariable(DirectoryVariable);
    static Action? _complete;

    internal static void CapturePumps()
    {
        if (!string.IsNullOrEmpty(EvidenceDirectory))
            VulkanValidationPump.TestPumps ??= new ConcurrentBag<VulkanValidationPump>();
    }

    internal static void ObserveExecution(string assembly)
    {
        string directory = EvidenceDirectory!;
        Directory.CreateDirectory(directory);
        if (!Log.IsConfigured)
        {
            var options = new LoggerOptions { Synchronous = true, MinimumLevel = LogLevel.Warn };
            options.Sinks.Add(new ConsoleSink(useStdErrForErrors: false));
            Log.Configure(options);
        }
        CapturePumps();
        var pumps = VulkanValidationPump.TestPumps!;
        string path = Path.Combine(directory, $"{assembly}-{Environment.ProcessId}");
        // The test platform ends the host soon after the session closes, so a write at process exit can be lost.
        _complete = () =>
            File.WriteAllText(path + ".pumps.json", JsonSerializer.Serialize(pumps.Select(pump => new
            {
                Mode = pump.Mode.ToString(),
                Purpose = (int)pump.TestPurpose,
                Session = pump.TestSession,
                Errors = pump.ErrorCount,
                ErrorEvents = pump.TestErrors,
                Managed = pump.TestManaged,
                Closed = pump.TestClosed,
            }).ToArray()));

        string audit = Path.Combine(directory, $"vulkan-{Environment.ProcessId}.jsonl");
        int previous = File.Exists(audit) ? File.ReadLines(audit).Count() : 0;
        File.WriteAllText(path + ".device.json", JsonSerializer.Serialize(Read()));
        if (File.Exists(audit))
            File.WriteAllLines(path + ".audit.jsonl", File.ReadLines(audit).Skip(previous));
    }

    internal static void CompleteExecution() => Interlocked.Exchange(ref _complete, null)?.Invoke();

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

        var caps = device.Capabilities;
        return new DeviceProof(provider?.GetType().Name, device.GetType().Name, caps.DeviceName, software,
            armed, device is CppGpuDevice cpp ? cpp.ValidationState.Errors : (uint)(pump?.ErrorCount ?? 0),
            caps.SupportsCompletionFences, (caps.SupportedMsaaSampleCounts & GpuSampleCounts.Four) != 0,
            (uint)caps.SupportedMsaaSampleCounts, caps.SupportsCompute, caps.SupportsTimestamps,
            caps.MaxFragmentStorageBuffers, caps.AttachmentUsages?.ToDictionary(row => row.Key.ToString(),
                row => row.Value.Select(usage => (uint)usage).ToArray()),
            device is CppGpuDevice ? NativeDigest() : null, Environment.GetEnvironmentVariable("KE_RENDERER"));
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
        bool Armed, uint Errors, bool CompletionFences, bool MsaaFour, uint SampleMask, bool Compute, bool Timestamps,
        int FragmentStorageBuffers, System.Collections.Generic.Dictionary<string, uint[]>? AttachmentUsages,
        string? NativeSha256, string? Renderer);
}
