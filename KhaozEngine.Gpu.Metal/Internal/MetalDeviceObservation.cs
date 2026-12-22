using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using KhaozEngine.Diagnostics;

namespace KhaozEngine.Gpu.Metal.Internal;

internal readonly record struct MetalDeviceIdentity(string? DeviceClass, int AppleFamily, ulong? RegistryId = null);

internal sealed record MetalDeviceOpen(string Id, string Device, string Adapter, string? DeviceClass, int AppleFamily,
    string ValidationClass, string? Fault, bool ApiValidationRequested, bool ShaderValidationRequested, bool CaptureRequested);

internal sealed record MetalDeviceOpenEvent(string Purpose, MetalDeviceOpen Data);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(MetalDeviceOpenEvent))]
internal partial class MetalDeviceObservationJson : JsonSerializerContext;

internal static class MetalDeviceObservation
{
    static readonly AsyncLocal<Action<IGpuDevice, MetalDeviceOpen>?> Slot = new();

    internal static bool IsActive => Slot.Value is not null;

    internal static void ReportCreated(IGpuDevice device, MetalDeviceIdentity identity, ILogger providerLog)
    {
        if (Slot.Value is not { } observer) return;

        var arming = MetalValidationReader.Current();
        var opened = new MetalDeviceOpen(Guid.NewGuid().ToString("N"), device.GetType().Name,
            device.Capabilities.DeviceName, identity.DeviceClass, identity.AppleFamily,
            MetalValidation.ClassifyDevice(identity.DeviceClass ?? "").ToString(), device.Diagnostics.DeviceLossReason,
            arming.DebugLayerArmed, arming.ShaderValidationArmed,
            Environment.GetEnvironmentVariable("MTL_CAPTURE_ENABLED") == "1");
        providerLog.Info(JsonSerializer.Serialize(new MetalDeviceOpenEvent("device-open", opened),
            MetalDeviceObservationJson.Default.MetalDeviceOpenEvent));
        observer(device, opened);
    }

    internal static IDisposable Use(Action<IGpuDevice, MetalDeviceOpen>? observer)
    {
        var scope = new Restore(Slot.Value);
        Slot.Value = observer;
        return scope;
    }

    sealed class Restore(Action<IGpuDevice, MetalDeviceOpen>? previous) : IDisposable
    {
        public void Dispose() => Slot.Value = previous;
    }
}
