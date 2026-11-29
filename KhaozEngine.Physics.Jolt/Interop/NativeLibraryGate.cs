using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using KhaozEngine.Physics.Jolt;

namespace KhaozEngine.Native.Interop;

internal enum NativeProbeStatus
{
    Ready,
    UnsupportedRid,
    LoadFailed,
    AbiMismatch,
}

internal readonly record struct NativeProbeResult(
    NativeProbeStatus Status, string RuntimeIdentifier, uint ExpectedAbi, uint? ActualAbi);

internal static class NativeLibraryGate
{
    private const string LibraryName = "khaoz_native";
    private const uint ExpectedAbi = KhaozNative.KHAOZ_NATIVE_ABI_VERSION;
    private static readonly Lazy<(NativeProbeResult Result, nint Handle)> Library = new(Load);

    internal static NativeProbeResult Probe() => Library.Value.Result;

    internal static void RequireAvailable()
    {
        NativeProbeResult result = Probe();
        if (result.Status == NativeProbeStatus.Ready)
            return;

        PhysicsBackendUnavailableReason reason = result.Status switch
        {
            NativeProbeStatus.UnsupportedRid => PhysicsBackendUnavailableReason.UnsupportedRid,
            NativeProbeStatus.LoadFailed => PhysicsBackendUnavailableReason.LoadFailed,
            NativeProbeStatus.AbiMismatch => PhysicsBackendUnavailableReason.AbiMismatch,
            _ => throw new InvalidOperationException($"Unknown native physics probe status {result.Status}."),
        };
        throw new PhysicsBackendUnavailableException(reason, result.RuntimeIdentifier, result.ExpectedAbi, result.ActualAbi);
    }

    internal static void RegisterResolver()
        => NativeLibrary.SetDllImportResolver(typeof(NativeLibraryGate).Assembly, ResolveImport);

    private static nint ResolveImport(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != LibraryName)
            return 0;

        // A zero handle would let the runtime bind to an unchecked library.
        RequireAvailable();
        return Library.Value.Handle;
    }

    private static unsafe (NativeProbeResult Result, nint Handle) Load()
    {
        string rid = RuntimeInformation.RuntimeIdentifier;
        string? file = rid switch
        {
            "win-x64" => "khaoz_native.dll",
            "osx-arm64" => "libkhaoz_native.dylib",
            "linux-x64" or "linux-arm64" => "libkhaoz_native.so",
            _ => null,
        };
        if (file is null)
            return (new(NativeProbeStatus.UnsupportedRid, rid, ExpectedAbi, null), 0);

        string ridAsset = Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", file);
        bool loaded = File.Exists(ridAsset)
            ? NativeLibrary.TryLoad(ridAsset, out nint handle)
            : NativeLibrary.TryLoad(LibraryName, typeof(NativeLibraryGate).Assembly,
                DllImportSearchPath.SafeDirectories | DllImportSearchPath.AssemblyDirectory, out handle);
        if (!loaded)
            return (new(NativeProbeStatus.LoadFailed, rid, ExpectedAbi, null), 0);

        uint? actualAbi = NativeLibrary.TryGetExport(handle, "khaoz_native_abi_version", out nint version)
            ? ((delegate* unmanaged[Cdecl]<uint>)version)()
            : null;
        if (actualAbi == ExpectedAbi && NativeLibrary.TryGetExport(handle, "khaoz_last_error_message", out _))
        {
            // The P/Invoke stubs cache entry points for the process lifetime.
            return (new(NativeProbeStatus.Ready, rid, ExpectedAbi, actualAbi), handle);
        }

        NativeLibrary.Free(handle);
        return (new(NativeProbeStatus.AbiMismatch, rid, ExpectedAbi, actualAbi), 0);
    }
}

internal static unsafe partial class KhaozNative
{
    static KhaozNative() => NativeLibraryGate.RegisterResolver();
}
