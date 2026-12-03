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
    static readonly ValidationSink Sink = new();
    static readonly ILogger ValidationLog = Log.Get("MetalValidationLogHost");

    internal static bool UsesSelectedProvider(string? assembly)
        => assembly is "KhaozEngine.Render.Tests" or "KhaozEngine.TileEdit.Tests";

    internal static bool Observes(string assembly)
        => UsesSelectedProvider(assembly) || assembly == "KhaozEngine.MapEditor.Tests" && !MetalTestProvider.IsCandidate;

    internal static void ObserveExecution(string assembly)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Metal evidence requires macOS.");
        GpuTestRegistration.SuppressProbeObservation = () => MetalDeviceObservation.Use(null);

        if (Log.Manager is { } manager)
        {
            manager.AddSink(Sink);
        }
        else
        {
            var options = new LoggerOptions { Synchronous = true, MinimumLevel = LogLevel.Info };
            options.Sinks.Add(Sink);
            options.Sinks.Add(new ConsoleSink(useStdErrForErrors: false));
            Log.Configure(options);
        }

        string directory = EvidenceDirectory!;
        Directory.CreateDirectory(directory);
        var provider = GpuBackendProviders.Require(GpuBackendKind.MetalNative);
        var proof = new HostProof(provider.GetType().Name, ProbeSink("host"),
            RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture.ToString(),
            provider is CppMetalProvider ? MacNativeTestImage.Read() : null);
        File.WriteAllText(Path.Combine(directory, $"{assembly}-{Environment.ProcessId}.host.json"),
            JsonSerializer.Serialize(proof, Json));
    }

    static bool ProbeSink(string purpose)
    {
        string marker = $"Metal suite {purpose} {Guid.NewGuid():N}";
        ValidationLog.Info(marker);
        Log.Flush();
        return Sink.Consume(marker);
    }

    internal sealed class Case : IDisposable
    {
        readonly ConcurrentQueue<ObservedDevice> _devices = new();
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
            return JsonSerializer.Serialize(new CaseProof(devices.Length > 0 && ProbeSink("case"), devices), Json);
        }

        public void Dispose() => _scope.Dispose();
    }

    static DeviceProof ReadDevice(ObservedDevice observed)
    {
        IGpuDevice device = observed.Device;
        var caps = device.Capabilities;
        var kind = MetalValidation.ClassifyDevice(observed.Identity.DeviceClass ?? "");
        string validationClass = MetalValidation.IsValidationDevice(kind) ? "Validation" : kind.ToString();
        var native = device as CppMetalDevice;
        return new(device.GetType().Name, caps.DeviceName, observed.Identity.DeviceClass, observed.Identity.AppleFamily,
            validationClass, caps.SupportsCompletionFences, caps.SupportsCompute, caps.SupportsTimestamps,
            native?.ReportedSampleMask ?? (uint)caps.SupportedMsaaSampleCounts,
            native?.ReportedColorAttachments ?? (uint)caps.MaxColorAttachments, caps.MaxRenderTexture2DDimension,
            device.Diagnostics.DeviceLossReason, observed.ApiValidationRequested, observed.ShaderValidationRequested,
            observed.CaptureRequested);
    }

    sealed class ValidationSink : ILogSink
    {
        readonly ConcurrentDictionary<string, byte> _markers = new();

        public void Emit(in LogEntry entry)
        {
            if (entry.Category == "MetalValidationLogHost" && entry.Message.StartsWith("Metal suite ", StringComparison.Ordinal))
                _markers.TryAdd(entry.Message, 0);
        }

        internal bool Consume(string marker) => _markers.TryRemove(marker, out _);
        public void Flush() { }
        public void Dispose() { }
    }

    sealed record ObservedDevice(IGpuDevice Device, MetalDeviceIdentity Identity,
        bool ApiValidationRequested, bool ShaderValidationRequested, bool CaptureRequested);
    sealed record HostProof(string Provider, bool ValidationSink, string OperatingSystem, string Architecture, MacNativeTestImage? Native);
    sealed record CaseProof(bool Sink, DeviceProof[] Devices);
    sealed record DeviceProof(string Device, string Adapter, string? DeviceClass, int AppleFamily, string ValidationClass,
        bool CompletionFences, bool Compute, bool Timestamps, uint SampleMask, uint ColorAttachmentCount, uint RenderTextureLimit,
        string? Fault, bool ApiValidationRequested, bool ShaderValidationRequested, bool CaptureRequested);
}
