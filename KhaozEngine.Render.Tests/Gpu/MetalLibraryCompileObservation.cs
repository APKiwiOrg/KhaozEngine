using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Metal.Internal.ObjC;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[SupportedOSPlatform("macos")]
internal static partial class MetalLibraryCompileObservation
{
    internal readonly record struct Options(string Source, nint Handle, bool? FastMathEnabled);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate nint NewLibrary(nint receiver, nint selector, nint source, nint options, nint errorOut);

    internal static IReadOnlyList<Options> Capture(nint device, Action compile)
        => Capture(ObjectGetClass(device), device, compile);

    /// <summary>Observes the compiles of either Metal device. The C++ one hides its MTLDevice, so its class is watched.</summary>
    internal static IReadOnlyList<Options> Capture(IGpuDevice device, Action compile)
    {
        if (device is MetalGpuDevice metal) return Capture(metal.Handle.Handle, compile);

        Assert.IsType<CppMetalDevice>(device);
        var representative = new MTLDevice(MTLDevice.CreateSystemDefault());
        Assert.False(representative.IsNull);
        try
        {
            return Capture(ObjectGetClass(representative.Handle), IntPtr.Zero, compile);
        }
        finally
        {
            representative.Release();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static IReadOnlyList<Options> Capture(nint adapterClass, nint device, Action compile)
    {
        nint selector = ObjCRuntime.Sel("newLibraryWithSource:options:error:");
        nint method = ClassGetInstanceMethod(adapterClass, selector);
        Assert.NotEqual(IntPtr.Zero, method);

        nint original = MethodGetImplementation(method);
        var forward = Marshal.GetDelegateForFunctionPointer<NewLibrary>(original);
        var received = new List<Options>();
        NewLibrary observe = (receiver, command, source, options, errorOut) =>
        {
            if (device == IntPtr.Zero ? ObjectGetClass(receiver) == adapterClass : receiver == device)
                received.Add(new(new NSString(source).ToManaged(), options,
                    options == IntPtr.Zero ? null : new MTLCompileOptions(options).GetFastMathEnabled()));
            return forward(receiver, command, source, options, errorOut);
        };
        nint replacement = Marshal.GetFunctionPointerForDelegate(observe);

        // A resolved Method can be inherited. Restoring its implementation leaves no class override.
        try
        {
            MethodSetImplementation(method, replacement);
            compile();
        }
        finally
        {
            MethodSetImplementation(method, original);
            GC.KeepAlive(observe);
        }

        return received;
    }

    [LibraryImport(ObjCRuntime.Objc, EntryPoint = "object_getClass")]
    private static partial nint ObjectGetClass(nint instance);

    [LibraryImport(ObjCRuntime.Objc, EntryPoint = "class_getInstanceMethod")]
    private static partial nint ClassGetInstanceMethod(nint type, nint selector);

    [LibraryImport(ObjCRuntime.Objc, EntryPoint = "method_getImplementation")]
    private static partial nint MethodGetImplementation(nint method);

    [LibraryImport(ObjCRuntime.Objc, EntryPoint = "method_setImplementation")]
    private static partial nint MethodSetImplementation(nint method, nint implementation);
}
