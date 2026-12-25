using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal static class NativeLibraryGate
{
    private const string LibraryName = "khaoz_native";
    private const uint ExpectedAbi = KhaozNative.KHAOZ_NATIVE_ABI_VERSION;
    private const DllImportSearchPath SearchPath =
        DllImportSearchPath.SafeDirectories | DllImportSearchPath.AssemblyDirectory;
    private static readonly Lazy<(NativeProbeResult Result, nint Handle, string? AssetPath)> Library = new(Load);

    internal static bool IsCurrentRuntimeSupported => ShipsFor(NativeRuntimeRid.CurrentAssetRid);

    /// <summary>Whether a native library ships for this asset RID.</summary>
    internal static bool ShipsFor(string? assetRid) => assetRid is not null && LibraryFileForRid(assetRid) is not null;

    internal static NativeProbeResult Probe() => Library.Value.Result;

    internal static nint Require()
    {
        var (result, handle, _) = Library.Value;
        return result.Status == NativeProbeStatus.Ready ? handle : throw new NativeLibraryUnavailableException(result);
    }

    internal static void RegisterResolver()
        => NativeLibrary.SetDllImportResolver(typeof(NativeLibraryGate).Assembly, ResolveImport);

    private static nint ResolveImport(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != LibraryName)
            return 0;

        nint handle = Require();
        if (RuntimeFeature.IsDynamicCodeSupported)
            return handle;

        // NativeAOT frees the resolver's reference when another thread wins P/Invoke fixup.
        var (result, _, assetPath) = Library.Value;
        if (TryLoad(assetPath, out nint importHandle))
        {
            if (importHandle == handle)
                return importHandle;
            NativeLibrary.Free(importHandle);
        }
        throw new NativeLibraryUnavailableException(result with { Status = NativeProbeStatus.LoadFailed, ActualAbi = null });
    }

    private static bool TryLoad(string? assetPath, out nint handle)
    {
        if (assetPath is not null)
            return NativeLibrary.TryLoad(assetPath, out handle);

        try
        {
            return NativeLibrary.TryLoad(LibraryName, typeof(NativeLibraryGate).Assembly, SearchPath, out handle);
        }
        catch (Exception)
        {
            // The host's AssemblyLoadContext callbacks can throw during named resolution.
            handle = 0;
            return false;
        }
    }

    private static string? LibraryFileForRid(string rid)
        => rid switch
        {
            "win-x64" => "khaoz_native.dll",
            "osx-arm64" => "libkhaoz_native.dylib",
            "linux-x64" or "linux-arm64" => "libkhaoz_native.so",
            _ => null,
        };

    private static string? ExistingAsset(string rid, string file)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", file);
        return File.Exists(path) ? path : null;
    }

    private static unsafe (NativeProbeResult Result, nint Handle, string? AssetPath) Load()
    {
        string rid = RuntimeInformation.RuntimeIdentifier;
        string? assetRid = NativeRuntimeRid.CurrentAssetRid;
        if (assetRid is null || LibraryFileForRid(assetRid) is not string file)
            return (new(NativeProbeStatus.UnsupportedRid, rid, ExpectedAbi, null), 0, null);

        string? assetPath = ExistingAsset(rid, file);
        if (assetPath is null && assetRid != rid)
            assetPath = ExistingAsset(assetRid, file);
        if (!TryLoad(assetPath, out nint handle))
            return (new(NativeProbeStatus.LoadFailed, rid, ExpectedAbi, null), 0, null);

        uint? actualAbi = NativeLibrary.TryGetExport(handle, "khaoz_native_abi_version", out nint version)
            ? ((delegate* unmanaged[Cdecl]<uint>)version)()
            : null;
        NativeProbeStatus status = actualAbi switch
        {
            null => NativeProbeStatus.MissingExport,
            not ExpectedAbi => NativeProbeStatus.AbiMismatch,
            _ => NativeLibrary.TryGetExport(handle, "khaoz_last_error_message", out _)
                ? NativeProbeStatus.Ready : NativeProbeStatus.MissingExport,
        };

        if (status == NativeProbeStatus.Ready)
            return (new(status, rid, ExpectedAbi, actualAbi), handle, assetPath);

        NativeLibrary.Free(handle);
        return (new(status, rid, ExpectedAbi, actualAbi), 0, null);
    }
}

internal static unsafe partial class KhaozNative
{
    static KhaozNative() => NativeLibraryGate.RegisterResolver();
}
