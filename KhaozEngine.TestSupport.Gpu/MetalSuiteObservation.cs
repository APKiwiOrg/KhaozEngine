using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.TestKit;
using KhaozEngine.Tests.Native;

namespace KhaozEngine.Tests.Gpu;

internal static class MetalSuiteObservation
{
    internal static string? EvidenceDirectory { get; } = Environment.GetEnvironmentVariable("KE_METAL_SUITE_EVIDENCE");

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static MetalValidationRecording? _recording;

    internal static bool UsesSelectedProvider(string? assembly)
        => assembly is "KhaozEngine.Render.Tests" or "KhaozEngine.TileEdit.Tests";

    internal static bool Observes(string assembly)
        => UsesSelectedProvider(assembly) || assembly == "KhaozEngine.MapEditor.Tests" && !MetalTestProvider.IsCandidate;

    internal static void ObserveExecution(string assembly)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Metal evidence requires macOS.");
        GpuTestRegistration.SuppressProbeObservation = () => MetalDeviceObservation.Use(null);

        string directory = EvidenceDirectory!;
        Directory.CreateDirectory(directory);
        int pid = Environment.ProcessId;
        string host = Path.Combine(directory, $"{assembly}-{pid}");
        var recording = new MetalValidationRecording(host + ".validation.jsonl", Json);
        _recording = recording;

        if (Log.Manager is { } manager)
        {
            manager.AddSink(recording);
        }
        else
        {
            var options = new LoggerOptions { Synchronous = true, MinimumLevel = LogLevel.Info };
            options.Sinks.Add(recording);
            options.Sinks.Add(new ConsoleSink(useStdErrForErrors: false));
            Log.Configure(options);
        }

        var provider = GpuBackendProviders.Require(GpuBackendKind.MetalNative);
        string providerName = provider.GetType().Name;
        string? evidence = recording.Record("host", new { Assembly = assembly, Pid = pid, Provider = providerName });
        var proof = new HostProof(providerName, evidence is not null, evidence,
            RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture.ToString(),
            provider is CppMetalProvider ? MacNativeTestImage.Read() : null);
        File.WriteAllText(host + ".host.json", JsonSerializer.Serialize(proof, Json));
    }

    internal sealed class Case : IDisposable
    {
        readonly ConcurrentQueue<ObservedDevice> _devices = new();
        readonly MetalValidationRecording? _caseRecording = _recording;
        readonly IDisposable _scope;

        internal Case() => _scope = MetalDeviceObservation.Use(Observe);

        void Observe(IGpuDevice device, MetalDeviceIdentity identity)
        {
            var arming = MetalValidationReader.Current();
            _devices.Enqueue(new(device, identity, arming.DebugLayerArmed, arming.ShaderValidationArmed,
                Environment.GetEnvironmentVariable("MTL_CAPTURE_ENABLED") == "1"));
        }

        internal string Encode()
        {
            var devices = _devices.Select(ReadDevice).ToArray();
            string? evidence = devices.Length > 0 ? _caseRecording?.Record("case", devices) : null;
            return JsonSerializer.Serialize(new CaseProof(evidence is not null, evidence, devices), Json);
        }

        public void Dispose() => _scope.Dispose();
    }

    static DeviceProof ReadDevice(ObservedDevice observed)
    {
        IGpuDevice device = observed.Device;
        var caps = device.Capabilities;
        var kind = MetalValidation.ClassifyDevice(observed.Identity.DeviceClass ?? "");
        var native = device as CppMetalDevice;
        return new(device.GetType().Name, caps.DeviceName, observed.Identity.DeviceClass, observed.Identity.AppleFamily,
            kind.ToString(), caps.SupportsCompletionFences, caps.SupportsCompute, caps.SupportsTimestamps,
            native?.ReportedSampleMask ?? (uint)caps.SupportedMsaaSampleCounts,
            native?.ReportedColorAttachments ?? (uint)caps.MaxColorAttachments, caps.MaxRenderTexture2DDimension,
            device.Diagnostics.DeviceLossReason, observed.ApiValidationRequested, observed.ShaderValidationRequested,
            observed.CaptureRequested);
    }

    sealed record ObservedDevice(IGpuDevice Device, MetalDeviceIdentity Identity,
        bool ApiValidationRequested, bool ShaderValidationRequested, bool CaptureRequested);
    sealed record HostProof(string Provider, bool ValidationSink, string? ValidationEvent,
        string OperatingSystem, string Architecture, MacNativeTestImage? Native);
    sealed record CaseProof(bool Sink, string? ValidationEvent, DeviceProof[] Devices);
    sealed record DeviceProof(string Device, string Adapter, string? DeviceClass, int AppleFamily, string ValidationClass,
        bool CompletionFences, bool Compute, bool Timestamps, uint SampleMask, uint ColorAttachmentCount, uint RenderTextureLimit,
        string? Fault, bool ApiValidationRequested, bool ShaderValidationRequested, bool CaptureRequested);
}
