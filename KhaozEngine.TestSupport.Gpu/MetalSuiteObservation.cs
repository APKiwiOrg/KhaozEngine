using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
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
    static readonly ConditionalWeakTable<IGpuDevice, MetalDeviceOpen> OpenedDevices = new();
    static readonly AsyncLocal<Case?> ActiveCase = new();
    static MetalValidationRecording? _recording;
    static Action? _complete;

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
        _complete = () => recording.Complete(host + ".validation-status.json", evidence);
        var proof = new HostProof(providerName, evidence is not null, evidence,
            RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture.ToString(),
            provider is CppMetalProvider ? MacNativeTestImage.Read() : null);
        File.WriteAllText(host + ".host.json", JsonSerializer.Serialize(proof, Json));
    }

    internal static void CompleteExecution() => Interlocked.Exchange(ref _complete, null)?.Invoke();

    internal static void ObserveDeviceUse(IGpuDevice device)
    {
        if (ActiveCase.Value is { } observed && OpenedDevices.TryGetValue(device, out var opened))
            observed.Record(device, opened);
    }

    internal sealed class Case : IDisposable
    {
        readonly ConcurrentDictionary<IGpuDevice, MetalDeviceOpen> _devices = new(ReferenceEqualityComparer.Instance);
        readonly MetalValidationRecording? _caseRecording = _recording;
        readonly Case? _previous = ActiveCase.Value;
        readonly IDisposable _scope;

        internal Case()
        {
            _scope = MetalDeviceObservation.Use(ObserveCreated);
            ActiveCase.Value = this;
        }

        void ObserveCreated(IGpuDevice device, MetalDeviceOpen opened)
        {
            OpenedDevices.Add(device, opened);
            Record(device, opened);
        }

        internal void Record(IGpuDevice device, MetalDeviceOpen opened) => _devices.TryAdd(device, opened);

        internal string Encode()
        {
            var devices = _devices.Select(entry => ReadDevice(entry.Key, entry.Value)).ToArray();
            string? evidence = devices.Length > 0 ? _caseRecording?.Record("case", devices) : null;
            return JsonSerializer.Serialize(new CaseProof(evidence is not null, evidence, devices), Json);
        }

        public void Dispose()
        {
            ActiveCase.Value = _previous;
            _scope.Dispose();
        }
    }

    static DeviceProof ReadDevice(IGpuDevice device, MetalDeviceOpen opened)
    {
        var caps = device.Capabilities;
        var native = device as CppMetalDevice;
        return new(opened.Device, opened.Adapter, opened.DeviceClass, opened.AppleFamily,
            opened.ValidationClass, caps.SupportsCompletionFences, caps.SupportsCompute, caps.SupportsTimestamps,
            native?.ReportedSampleMask ?? (uint)caps.SupportedMsaaSampleCounts,
            native?.ReportedColorAttachments ?? (uint)caps.MaxColorAttachments, caps.MaxRenderTexture2DDimension,
            device.Diagnostics.DeviceLossReason, opened.ApiValidationRequested, opened.ShaderValidationRequested,
            opened.CaptureRequested, opened.Id, opened.Fault);
    }

    sealed record HostProof(string Provider, bool ValidationSink, string? ValidationEvent,
        string OperatingSystem, string Architecture, MacNativeTestImage? Native);
    sealed record CaseProof(bool Sink, string? ValidationEvent, DeviceProof[] Devices);
    sealed record DeviceProof(string Device, string Adapter, string? DeviceClass, int AppleFamily, string ValidationClass,
        bool CompletionFences, bool Compute, bool Timestamps, uint SampleMask, uint ColorAttachmentCount, uint RenderTextureLimit,
        string? Fault, bool ApiValidationRequested, bool ShaderValidationRequested, bool CaptureRequested,
        string OpenEvent, string? OpenFault);
}
