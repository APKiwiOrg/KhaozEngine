using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal static unsafe class CppMetalIdentity
{
    [ThreadStatic] static MetalDeviceIdentity _identity;

    internal static int Open(in khaoz_gpu_device_diagnostic_desc description, ulong* handle, khaoz_gpu_refusal* refusal,
        bool observe, out MetalDeviceIdentity identity)
    {
        var request = description;
        using var observation = Observe(ref request.legacy, observe);
        int status = KhaozNative.khaoz_gpu_device_create_v2(&request, handle, refusal);
        identity = observation.Identity;
        return status;
    }

    internal static Observation Observe(ref khaoz_gpu_device_desc request, bool observe)
    {
        var previous = _identity;
        _identity = default;
        if (observe) request.validation_sink = &Receive;
        return new(previous);
    }

    internal readonly ref struct Observation(MetalDeviceIdentity previous)
    {
        internal MetalDeviceIdentity Identity => _identity;
        public void Dispose() => _identity = previous;
    }

    internal static MetalDeviceIdentity ReadObservation(MetalDeviceIdentity identity, string? kind, string? value)
    {
        if (kind == "MetalDeviceClass" && value is not null)
            return identity with { DeviceClass = value };
        if (kind == "MetalDeviceAppleFamily" && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int family))
            return identity with { AppleFamily = family };
        if (kind == "MetalDeviceRegistryId" && ulong.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong registryId))
            return identity with { RegistryId = registryId };
        return identity;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Receive(void* context, uint isError, int code, sbyte* name, sbyte* text)
    {
        try
        {
            if (isError != 0) return;
            string? kind = Marshal.PtrToStringUTF8((nint)name);
            string? value = Marshal.PtrToStringUTF8((nint)text);
            _identity = ReadObservation(_identity, kind, value);
        }
        catch (Exception)
        {
            _identity = default;
        }
    }
}
