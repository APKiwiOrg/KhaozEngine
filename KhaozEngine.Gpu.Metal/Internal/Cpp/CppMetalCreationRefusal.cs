using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.MetalBackendCreationRefusal;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

/// <summary>The creation refusals the headless and windowed C++ Metal paths share.</summary>
internal static unsafe class CppMetalCreationRefusal
{
    internal static void RequireNativeLibrary(string operation, GpuWindowKind? window = null)
    {
        try
        {
            NativeGpuApi.Require();
        }
        catch (NativeLibraryUnavailableException error)
        {
            throw NativeLibrary(error, operation, window);
        }
    }

    internal static MetalBackendCreationUnsupportedException NativeLibrary(NativeLibraryUnavailableException error,
        string operation, GpuWindowKind? window = null)
        => new(NativeLibraryUnavailable, "The C++ Metal backend cannot load the shared native runtime.", error)
        {
            Backend = GpuBackendKind.MetalNative,
            WindowKind = window,
            Operation = operation,
            RuntimeIdentifier = error.RuntimeIdentifier,
            ExpectedAbi = error.ExpectedAbi,
            ActualAbi = error.ActualAbi,
        };

    internal static Exception Project(int status, in khaoz_gpu_refusal refusal, string message, string operation,
        GpuWindowKind? window = null) => (khaoz_gpu_reason)refusal.reason switch
        {
            KHAOZ_GPU_REASON_BACKEND_UNAVAILABLE => new MetalBackendCreationUnsupportedException(CandidateUnavailable, message)
            {
                Backend = GpuBackendKind.MetalNative,
                WindowKind = window,
                Operation = operation,
            },
            KHAOZ_GPU_REASON_NO_DEVICES => new MetalBackendCreationStateException(EligibleDeviceMissing, message)
            {
                Detail = message,
                WindowKind = window,
                Operation = operation,
            },
            KHAOZ_GPU_REASON_DRIVER => new MetalBackendCreationStateException(CommandQueueUnavailable, message)
            {
                DeviceName = SystemDefaultName(),
                Detail = Marshal.PtrToStringUTF8((nint)refusal.driver_call),
                WindowKind = window,
                Operation = operation,
            },
            _ => CppMetalCall.Refusal(status, in refusal, operation, message),
        };

    static string? SystemDefaultName() => OperatingSystem.IsMacOS()
        ? MetalSupportProbe.ReadFacts(MetalDeviceSelection.Parse(null)).DeviceName : null;
}
