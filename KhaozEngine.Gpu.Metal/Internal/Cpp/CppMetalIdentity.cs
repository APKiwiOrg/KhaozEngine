using System;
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
        if (observe) request.legacy.validation_sink = &Receive;
        _identity = default;
        try
        {
            int status = KhaozNative.khaoz_gpu_device_create_v2(&request, handle, refusal);
            identity = _identity;
            return status;
        }
        finally
        {
            _identity = default;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Receive(void* context, uint isError, int code, sbyte* name, sbyte* text)
    {
        try
        {
            if (isError != 0) return;
            string? kind = Marshal.PtrToStringUTF8((nint)name);
            string? value = Marshal.PtrToStringUTF8((nint)text);
            if (kind == "MetalDeviceClass" && value is not null)
                _identity = _identity with { DeviceClass = value };
            else if (kind == "MetalDeviceAppleFamily" && value is { Length: 1 } && value[0] is >= '0' and <= '9')
                _identity = _identity with { AppleFamily = value[0] - '0' };
        }
        catch (Exception)
        {
            _identity = default;
        }
    }
}
