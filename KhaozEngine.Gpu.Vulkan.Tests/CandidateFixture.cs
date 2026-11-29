using System;
using System.Runtime.InteropServices;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

internal sealed class CandidateFixture : IDisposable
{
    internal enum Command : byte
    {
        FailNextIdle = 1,
        HoldBlockingWait = 2,
        AwaitBlockingWait = 3,
        ReleaseBlockingWait = 4,
        ReportValidationError = 5,
        NoDevices = 6,
        RejectAdapters = 7,
        RequireSyncValidation = 8,
        RequireValidationOff = 9,
        HoldSubmit = 10,
        AwaitSubmit = 11,
        ReleaseSubmit = 12,
        ReleaseOnlyWaitedSubmissions = 14,
        DisableFloatControls = 15,
        HoldShaderCreation = 16,
        AwaitShaderCreation = 17,
        ReleaseShaderCreation = 18,
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void Control(Command command);

    readonly nint _library;
    readonly Control _control;

    internal CandidateFixture()
    {
        string path = Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")
            ?? throw new InvalidOperationException("The GPU fixture loader path is required.");
        _library = NativeLibrary.Load(path);
        try
        {
            _control = Marshal.GetDelegateForFunctionPointer<Control>(
                NativeLibrary.GetExport(_library, "gpu_fixture_control"));
        }
        catch
        {
            NativeLibrary.Free(_library);
            throw;
        }
    }

    internal void Invoke(Command command) => _control(command);

    public void Dispose() => NativeLibrary.Free(_library);
}
