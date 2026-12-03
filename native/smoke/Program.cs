using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.NativeSmoke;

internal static class Program
{
    private const uint ExpectedAbi = KhaozNative.KHAOZ_NATIVE_ABI_VERSION;
    private const string NoticeFile = "THIRD-PARTY-NOTICES.txt";

    private static int Main(string[] args)
    {
        if (args.Length != 2)
            throw new ArgumentException("Pass the expected process RID and smoke mode (jit, portable, aot, staged or unsupported).");

        string rid = args[0];
        string mode = args[1];
        NativeProbeResult probe = NativeLibraryGate.Probe();
        string? checkedAsset = null;
        bool passed = probe.RuntimeIdentifier == rid && probe.ExpectedAbi == ExpectedAbi && mode switch
        {
            "unsupported" => RefusesUnsupportedRid(probe),
            "jit" or "portable" or "aot" => (mode != "aot") == RuntimeFeature.IsDynamicCodeSupported
                && probe.Status == NativeProbeStatus.Ready && probe.ActualAbi == ExpectedAbi
                && CoreQueriesSucceed()
                && TryConfirmPackagedModule(rid, NativeLibraryGate.Require(), mode == "portable", out checkedAsset)
                && PhysicsQueriesSucceed(),
            "staged" => probe.Status == NativeProbeStatus.Ready && probe.ActualAbi == ExpectedAbi
                && CoreQueriesSucceed() && PhysicsQueriesSucceed(),
            _ => false,
        };
        Console.WriteLine($"Probe {probe.Status}, RID {probe.RuntimeIdentifier}, ABI {probe.ActualAbi}, module {checkedAsset}");
        if (passed)
            Console.WriteLine($"PASS {rid} {mode}");
        return passed ? 0 : 1;
    }

    private static bool PhysicsQueriesSucceed()
    {
#if KHAOZ_NATIVE_SMOKE_AOT
        return Environment.GetEnvironmentVariable("KE_NATIVE_PHYSICS") != "1" || PhysicsSmoke.JoltQueriesSucceed();
#else
        using var bepu = new Physics.Bepu.BepuPhysicsWorld();
        return PhysicsSmoke.StepAndQuery(bepu)
            && (Environment.GetEnvironmentVariable("KE_NATIVE_PHYSICS") != "1" || PhysicsSmoke.JoltQueriesSucceed());
#endif
    }

    private static unsafe bool CoreQueriesSucceed() =>
        KhaozNative.khaoz_native_abi_version() == ExpectedAbi
        && KhaozNative.khaoz_last_error_message(null, 0) == 0;

    private static bool RefusesUnsupportedRid(NativeProbeResult probe)
    {
        if (probe.Status != NativeProbeStatus.UnsupportedRid || probe.ActualAbi is not null)
            return false;
        try
        {
            NativeLibraryGate.Require();
            return false;
        }
        catch (NativeLibraryUnavailableException refusal)
        {
            return refusal.Reason == NativeProbeStatus.UnsupportedRid
                && refusal.RuntimeIdentifier == probe.RuntimeIdentifier
                && refusal.ExpectedAbi == ExpectedAbi && refusal.ActualAbi is null;
        }
    }

    private static bool TryConfirmPackagedModule(string rid, nint expected, bool portable, out string? asset)
    {
        string name = rid switch
        {
            "osx-arm64" => "libkhaoz_native.dylib",
            "win-x64" => "khaoz_native.dll",
            "linux-x64" or "linux-arm64" => "libkhaoz_native.so",
            _ => throw new ArgumentOutOfRangeException(nameof(rid)),
        };
        string cache = RequiredVariable("NUGET_PACKAGES");
        string version = RequiredVariable("KHAOZ_NATIVE_VERSION");
        string packageAsset = Path.Combine(cache, "khaozengine.native", version, "runtimes", rid, "native", name);
        string flat = Path.Combine(AppContext.BaseDirectory, name);
        asset = !portable && File.Exists(flat)
            ? flat
            : Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", name);
        string notice = Path.Combine(Path.GetDirectoryName(asset)!, NoticeFile);
        string packageNotice = Path.Combine(cache, "khaozengine.native", version, NoticeFile);
        if (!File.Exists(notice) || !HaveSameDigest(notice, packageNotice) || !File.Exists(asset)
            || !HaveSameDigest(asset, packageAsset) || !NativeLibrary.TryLoad(asset, out nint actual))
            return false;

        try
        {
            return actual == expected;
        }
        finally
        {
            NativeLibrary.Free(actual);
        }
    }

    private static string RequiredVariable(string name) =>
        Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($"Set {name} for the package smoke.");

    private static bool HaveSameDigest(string first, string second)
    {
        using FileStream firstFile = File.OpenRead(first);
        using FileStream secondFile = File.OpenRead(second);
        return SHA256.HashData(firstFile).AsSpan().SequenceEqual(SHA256.HashData(secondFile));
    }
}
