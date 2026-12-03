using System;
using System.Threading;

namespace KhaozEngine.Gpu.Metal.Internal;

internal readonly record struct MetalDeviceIdentity(string? DeviceClass, int AppleFamily);

internal static class MetalDeviceObservation
{
    static readonly AsyncLocal<Action<IGpuDevice, MetalDeviceIdentity>?> Slot = new();

    internal static Action<IGpuDevice, MetalDeviceIdentity>? Current => Slot.Value;

    internal static IDisposable Use(Action<IGpuDevice, MetalDeviceIdentity>? observer)
    {
        var scope = new Restore(Slot.Value);
        Slot.Value = observer;
        return scope;
    }

    sealed class Restore(Action<IGpuDevice, MetalDeviceIdentity>? previous) : IDisposable
    {
        public void Dispose() => Slot.Value = previous;
    }
}
