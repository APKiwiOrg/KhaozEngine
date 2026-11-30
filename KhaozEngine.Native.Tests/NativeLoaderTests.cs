using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;
using Xunit;

namespace KhaozEngine.Tests.Native;

public sealed class NativeLoaderTests
{
    [NativeFact]
    public Task LoaderRefusesUninstalledLibrary() => RunProbe("absent");

    [NativeFact]
    public Task LoaderRefusesWhenHostResolutionFails() => RunProbe("host-load-failure");

    [NativeFact]
    public Task LoaderRefusesStaleAbi() => RunProbe("stale", "khaoz_native_stale_abi_fixture");

    [NativeFact]
    public Task LoaderRefusesMissingDiagnosticExport() => RunProbe("missing-export", "khaoz_native_missing_export_fixture");

    [NativeFact]
    public Task LastErrorIsThreadLocal() => RunProbe("diagnostics", "khaoz_native_diagnostics_fixture");

    [NativeFact]
    public Task LastErrorIsValidUtf8() => RunProbe("diagnostics-utf8", "khaoz_native_diagnostics_fixture");

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LoaderAcceptsCurrentAbi(bool flattened) => RunProbe("current", "khaoz_native", flattened);

    [NativeFact]
    public Task ChildResolvesStagedLibraryFromTestOutput()
    {
        string output = AppContext.BaseDirectory;
        string file = LibraryFileName("khaoz_native");
        Assert.True(File.Exists(Path.Combine(output, file)));
        Assert.True(File.Exists(AssetPath("khaoz_native")));
        return RunChild(output, output, "current");
    }

    [NativeTheory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("1")]
    public Task NativeGateHonorsOptIn(string? value)
        => RunProbe("native-gate", value == "1" ? null : "khaoz_native", argument: value);

    [NativeTheory]
    [InlineData("empty", true)]
    [InlineData("empty", false)]
    [InlineData("null", true)]
    [InlineData("throw", false)]
    public Task DeferredNativeTheoryReportsFailure(string source, bool installed)
        => RunProbe(installed ? "native-deferred-ready" : "native-deferred-missing",
            installed ? "khaoz_native" : null, argument: source);

    [NativeTheory]
    [InlineData(0u, true)]
    [InlineData(1u, false)]
    public unsafe void LayoutComparisonUsesNativeSizeAndOffsets(uint fixture, bool matches)
    {
        nint library = NativeLibrary.Load(AssetPath("khaoz_native_abi_layout_fixture"));
        try
        {
            var layout = (delegate* unmanaged[Cdecl]<uint, uint, uint>)NativeLibrary.GetExport(library, "khaoz_test_abi_layout");
            Assert.Equal((uint)Unsafe.SizeOf<LayoutRecord>(), layout(fixture, 0));
            uint[] nativeOffsets = [layout(fixture, 1), layout(fixture, 2), layout(fixture, 3)];
            uint[] managedOffsets = [
                OffsetOf(nameof(LayoutRecord.Kind)),
                OffsetOf(nameof(LayoutRecord.Flags)),
                OffsetOf(nameof(LayoutRecord.Handle)),
            ];
            if (matches)
                Assert.Equal(managedOffsets, nativeOffsets);
            else
                Assert.NotEqual<uint>(managedOffsets, nativeOffsets);
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    [NativeFact]
    public void AudioStatusLayoutPreservesAbi5Offsets()
    {
        Assert.Equal(56, Unsafe.SizeOf<khaoz_audio_status>());
        int[] offsets = [
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.frames_mixed)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.sink_frames)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.sink_silence_frames)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.music_underrun_frames)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.music_state)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.music_decode_reason)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.active_one_shots)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.active_loops)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.device_available)),
            (int)Marshal.OffsetOf<khaoz_audio_status>(nameof(khaoz_audio_status.device_backend)),
        ];
        Assert.Equal(new[] { 0, 8, 16, 24, 32, 36, 40, 44, 48, 52 }, offsets);
    }

    private static uint OffsetOf(string field) => (uint)Marshal.OffsetOf<LayoutRecord>(field);

    [StructLayout(LayoutKind.Sequential)]
    private struct LayoutRecord
    {
        public uint Kind;
        public uint Flags;
        public ulong Handle;
    }

    private static string AssetPath(string name) => name == "khaoz_native"
        ? Path.Combine(AppContext.BaseDirectory, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", LibraryFileName(name))
        : Path.Combine(AppContext.BaseDirectory, "NativeTestAssets", LibraryFileName(name));

    private static string LibraryFileName(string name) => OperatingSystem.IsWindows() ? name + ".dll"
        : OperatingSystem.IsMacOS() ? "lib" + name + ".dylib" : "lib" + name + ".so";

    private static async Task RunProbe(string scenario, string? asset = null, bool flattened = false, string? argument = null)
    {
        DirectoryInfo probeDirectory = Directory.CreateTempSubdirectory("ke-native-abi-");
        try
        {
            string output = AppContext.BaseDirectory;
            string nativeFile = LibraryFileName("khaoz_native");
            foreach (string source in Directory.EnumerateFiles(output))
            {
                string name = Path.GetFileName(source);
                if (name != nativeFile)
                    File.Copy(source, Path.Combine(probeDirectory.FullName, name));
            }

            string rid = RuntimeInformation.RuntimeIdentifier;
            string nativeDirectory = flattened ? probeDirectory.FullName
                : Path.Combine(probeDirectory.FullName, "runtimes", rid, "native");
            Directory.CreateDirectory(nativeDirectory);
            if (asset is not null)
                File.Copy(AssetPath(asset), Path.Combine(nativeDirectory, nativeFile));

            await RunChild(probeDirectory.FullName, probeDirectory.CreateSubdirectory("working").FullName, scenario,
                scenario == "absent" ? AssetPath("khaoz_native") : argument);
        }
        finally
        {
            probeDirectory.Delete(recursive: true);
        }
    }

    private static async Task RunChild(string assemblyDirectory, string workingDirectory, string scenario, string? argument = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.Environment.Remove("LD_LIBRARY_PATH");
        start.Environment.Remove("DYLD_LIBRARY_PATH");
        start.Environment.Remove("DYLD_FALLBACK_LIBRARY_PATH");
        start.ArgumentList.Add(Path.Combine(assemblyDirectory, typeof(NativeLoaderTests).Assembly.GetName().Name + ".dll"));
        start.ArgumentList.Add(scenario);
        if (argument is not null)
            start.ArgumentList.Add(argument);
        if (scenario == "native-gate")
        {
            if (argument is null)
                start.Environment.Remove("KE_NATIVE_TESTS");
            else
                start.Environment["KE_NATIVE_TESTS"] = argument;
        }
        using Process child = Process.Start(start) ?? throw new InvalidOperationException("The native ABI probe did not start.");
        Task<string> error = child.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await child.WaitForExitAsync(timeout.Token);
            Assert.True(child.ExitCode == 0, $"The native ABI probe exited {child.ExitCode}. {await error}");
        }
        catch (OperationCanceledException)
        {
            if (!child.HasExited)
                child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
            throw;
        }
    }

    public static unsafe int Main(string[] args)
    {
        if (args.Length is < 1 or > 2)
            return 2;

        switch (args[0])
        {
            case "absent":
                AssertRefused(NativeProbeStatus.LoadFailed, null);
                string rid = RuntimeInformation.RuntimeIdentifier;
                string installed = Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", LibraryFileName("khaoz_native"));
                File.Copy(args[1], installed);
                Assert.Equal(NativeProbeStatus.LoadFailed, NativeLibraryGate.Probe().Status);
                break;
            case "host-load-failure":
                AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
                    name == "khaoz_native" ? throw new FileLoadException() : 0;
                AssertRefused(NativeProbeStatus.LoadFailed, null);
                break;
            case "stale":
                AssertRefused(NativeProbeStatus.AbiMismatch, 4u);
                break;
            case "missing-export":
                AssertRefused(NativeProbeStatus.MissingExport, 5u);
                break;
            case "diagnostics":
                NativeDiagnosticProbe.Verify();
                break;
            case "diagnostics-utf8":
                NativeDiagnosticProbe.VerifyUtf8();
                break;
            case "native-gate":
                NativeTestGateProbe.Verify(args.Length == 2 ? args[1] : null).GetAwaiter().GetResult();
                break;
            case "native-deferred-ready":
            case "native-deferred-missing":
                NativeTestGateProbe.VerifyDeferred(args[1], args[0] == "native-deferred-ready").GetAwaiter().GetResult();
                break;
            case "current":
                Assert.Equal(5u, KhaozNative.khaoz_native_abi_version());
                Assert.Equal(new(NativeProbeStatus.Ready, RuntimeInformation.RuntimeIdentifier, 5u, 5u), NativeLibraryGate.Probe());
                Assert.NotEqual(nint.Zero, NativeLibraryGate.Require());
                byte initial = 1;
                Assert.Equal(0u, KhaozNative.khaoz_last_error_message((sbyte*)&initial, 1u));
                Assert.Equal(0, initial);
                break;
            default:
                return 2;
        }

        return 0;
    }

    private static void AssertRefused(NativeProbeStatus reason, uint? actualAbi)
    {
        var importFailure = Assert.Throws<NativeLibraryUnavailableException>(() => KhaozNative.khaoz_native_abi_version());
        var explicitFailure = Assert.Throws<NativeLibraryUnavailableException>(() => NativeLibraryGate.Require());
        Assert.Equal(new(reason, RuntimeInformation.RuntimeIdentifier, 5u, actualAbi), NativeLibraryGate.Probe());
        AssertRefusal(importFailure, reason, actualAbi);
        AssertRefusal(explicitFailure, reason, actualAbi);
    }

    private static void AssertRefusal(NativeLibraryUnavailableException error, NativeProbeStatus reason, uint? actualAbi)
    {
        Assert.Equal(reason, error.Reason);
        Assert.Equal(RuntimeInformation.RuntimeIdentifier, error.RuntimeIdentifier);
        Assert.Equal(5u, error.ExpectedAbi);
        Assert.Equal(actualAbi, error.ActualAbi);
    }
}
