using System;
using System.IO;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.NativeSmoke;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("Usage: NativeSmoke <expected-rid>");
            return 2;
        }

        string expectedRid = args[0];
        string file = expectedRid switch
        {
            "win-x64" => "khaoz_native.dll",
            "osx-arm64" => "libkhaoz_native.dylib",
            "linux-x64" or "linux-arm64" => "libkhaoz_native.so",
            _ => throw new ArgumentException($"Unsupported smoke RID {expectedRid}.", nameof(args)),
        };
        string packageAsset = Path.Combine(AppContext.BaseDirectory, "runtimes", expectedRid, "native", file);
        if (!File.Exists(packageAsset))
        {
            Console.Error.WriteLine($"Missing NuGet runtime asset {packageAsset}");
            return 1;
        }

        NativeProbeResult probe = NativeLibraryGate.Probe();
        Console.WriteLine($"Probe {probe.Status}, RID {probe.RuntimeIdentifier}, ABI {probe.ActualAbi}, asset {packageAsset}");
        if (probe is not { Status: NativeProbeStatus.Ready, ExpectedAbi: 4u, ActualAbi: 4u }
            || probe.RuntimeIdentifier != expectedRid)
            return 1;

        uint abi = KhaozNative.khaoz_native_abi_version();
        Console.WriteLine($"Generated binding ABI {abi}");
        return abi == 4u ? 0 : 1;
    }
}
