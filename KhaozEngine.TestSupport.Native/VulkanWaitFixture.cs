using System;
using System.Runtime.InteropServices;

namespace KhaozEngine.Tests.Native;

public sealed class VulkanWaitFixture : IDisposable
{
    readonly nint _library;

    public VulkanWaitFixture()
    {
        string path = Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")
            ?? throw new InvalidOperationException("The Vulkan wait fixture loader path is required.");
        _library = NativeLibrary.Load(path);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void Control(byte command);

    public void LimitFragmentStorage() => Invoke(34);

    public void LoseNextCounterRead() => Invoke(48);

    void Invoke(byte command) =>
        Marshal.GetDelegateForFunctionPointer<Control>(
            NativeLibrary.GetExport(_library, "gpu_fixture_control"))(command);

    public void Dispose() => NativeLibrary.Free(_library);
}
