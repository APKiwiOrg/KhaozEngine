using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using KhaozEngine.Native.Interop;
using KhaozEngine.Windowing;

namespace KhaozEngine.Gpu.Qualification;

public enum StartupRuntimeMode
{
    [JsonStringEnumMemberName("JIT")] Jit,
    [JsonStringEnumMemberName("NativeAOT")] NativeAot,
}

public sealed record StartupResult<T>(T? Host, StartupReport Report) : IDisposable where T : class, IDisposable
{
    public void Dispose() => Host?.Dispose();
}

public sealed record StartupReport(int Schema, string? Pin, GpuBackendKind Backend, StartupRuntimeMode RuntimeMode,
    StartupSuccess? Started = null, StartupRefusal? Refusal = null)
{
    internal static StartupRuntimeMode CurrentRuntimeMode => RuntimeFeature.IsDynamicCodeSupported
        ? StartupRuntimeMode.Jit : StartupRuntimeMode.NativeAot;

    public void Write(Stream destination) => JsonSerializer.Serialize(destination, this, StartupJson.Default.StartupReport);
}

public sealed record StartupSuccess(GpuBackendSource SelectionSource, GpuWindowKind? WindowKind,
    StartupAssemblyIdentity Provider, StartupAssemblyIdentity Device, NativeModuleIdentity NativeModule,
    StartupDeviceIdentity Adapter, StartupAssemblyIdentity GpuAssembly, StartupAssemblyIdentity? WindowingAssembly,
    StartupAssemblyIdentity NativeAssembly, StartupAssemblyIdentity QualificationAssembly, StartupValidation Validation)
{
    internal static StartupSuccess Read(IGpuBackendProvider provider, IGpuDevice device, GpuBackendSelection selection,
        GpuWindowKind? window) => new(selection.Source, window, StartupAssemblyIdentity.Read(provider.GetType()),
        StartupAssemblyIdentity.Read(device.GetType()), NativeModuleIdentity.Read(), StartupDeviceIdentity.Read(device),
        StartupAssemblyIdentity.Read(typeof(GpuDeviceContext)), window.HasValue ? StartupAssemblyIdentity.Read(typeof(AppWindow)) : null,
        StartupAssemblyIdentity.Read(typeof(KhaozNative)), StartupAssemblyIdentity.Read(typeof(StartupReport)),
        StartupValidation.Read(device));
}

public sealed record StartupAssemblyIdentity(string Type, string Assembly)
{
    internal static StartupAssemblyIdentity Read(Type type) => new(type.FullName!, type.Assembly.FullName!);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(StartupReport))]
public partial class StartupJson : JsonSerializerContext;
