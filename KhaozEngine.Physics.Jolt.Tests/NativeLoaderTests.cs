using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class NativeLoaderTests
{
    [Fact]
    public Task LoaderRefusesUninstalledLibrary() => RunProbe("absent");

    [Fact]
    public Task LoaderRefusesS0Abi() => RunProbe("stale", "khaoz_native_stale_abi_fixture");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LoaderAcceptsCurrentAbi(bool flattened) => RunProbe("current", "khaoz_native", flattened);

    [Theory]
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

    private static uint OffsetOf(string field) => (uint)Marshal.OffsetOf<LayoutRecord>(field);

    [StructLayout(LayoutKind.Sequential)]
    private struct LayoutRecord
    {
        public uint Kind;
        public uint Flags;
        public ulong Handle;
    }

    private static string AssetPath(string name)
        => Path.Combine(AppContext.BaseDirectory, "NativeTestAssets", LibraryFileName(name));

    private static string LibraryFileName(string name) => OperatingSystem.IsWindows() ? name + ".dll"
        : OperatingSystem.IsMacOS() ? "lib" + name + ".dylib" : "lib" + name + ".so";

    private static async Task RunProbe(string scenario, string? asset = null, bool flattened = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        DirectoryInfo probeDirectory = Directory.CreateTempSubdirectory("ke-physics-abi-");
        try
        {
            string output = AppContext.BaseDirectory;
            foreach (string source in Directory.EnumerateFiles(output))
                File.Copy(source, Path.Combine(probeDirectory.FullName, Path.GetFileName(source)));

            string rid = RuntimeInformation.RuntimeIdentifier;
            string nativeDirectory = flattened ? probeDirectory.FullName
                : Path.Combine(probeDirectory.FullName, "runtimes", rid, "native");
            Directory.CreateDirectory(nativeDirectory);
            if (asset is not null)
                File.Copy(AssetPath(asset), Path.Combine(nativeDirectory, LibraryFileName("khaoz_native")));

            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                WorkingDirectory = probeDirectory.CreateSubdirectory("working").FullName,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            start.Environment.Remove("LD_LIBRARY_PATH");
            start.Environment.Remove("DYLD_LIBRARY_PATH");
            start.Environment.Remove("DYLD_FALLBACK_LIBRARY_PATH");
            start.ArgumentList.Add(Path.Combine(probeDirectory.FullName, typeof(NativeLoaderTests).Assembly.GetName().Name + ".dll"));
            start.ArgumentList.Add(scenario);
            if (scenario == "absent")
                start.ArgumentList.Add(AssetPath("khaoz_native"));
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
        finally
        {
            probeDirectory.Delete(recursive: true);
        }
    }

    public static unsafe int Main(string[] args)
    {
        if (args.Length is < 1 or > 2)
            return 2;

        switch (args[0])
        {
            case "absent":
                AssertRefused(NativeProbeStatus.LoadFailed, PhysicsBackendUnavailableReason.LoadFailed, null);
                string rid = RuntimeInformation.RuntimeIdentifier;
                string installed = Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", LibraryFileName("khaoz_native"));
                File.Copy(args[1], installed);
                Assert.Equal(NativeProbeStatus.LoadFailed, NativeLibraryGate.Probe().Status);
                break;
            case "stale":
                AssertRefused(NativeProbeStatus.AbiMismatch, PhysicsBackendUnavailableReason.AbiMismatch, 3u);
                break;
            case "current":
                Assert.Equal(4u, KhaozNative.khaoz_native_abi_version());
                Assert.Equal(new(NativeProbeStatus.Ready, RuntimeInformation.RuntimeIdentifier, 4u, 4u), NativeLibraryGate.Probe());
                NativeLibraryGate.RequireAvailable();
                byte initial = 1;
                Assert.Equal(0u, KhaozNative.khaoz_last_error_message((sbyte*)&initial, 1u));
                Assert.Equal(0, initial);
                break;
            default:
                return 2;
        }

        return 0;
    }

    private static void AssertRefused(NativeProbeStatus status, PhysicsBackendUnavailableReason reason, uint? actualAbi)
    {
        var importFailure = Assert.Throws<PhysicsBackendUnavailableException>(() => KhaozNative.khaoz_native_abi_version());
        var explicitFailure = Assert.Throws<PhysicsBackendUnavailableException>(NativeLibraryGate.RequireAvailable);
        Assert.Equal(new(status, RuntimeInformation.RuntimeIdentifier, 4u, actualAbi), NativeLibraryGate.Probe());
        AssertRefusal(importFailure, reason, actualAbi);
        AssertRefusal(explicitFailure, reason, actualAbi);
    }

    private static void AssertRefusal(PhysicsBackendUnavailableException error, PhysicsBackendUnavailableReason reason, uint? actualAbi)
    {
        Assert.Equal(reason, error.Reason);
        Assert.Equal(RuntimeInformation.RuntimeIdentifier, error.RuntimeIdentifier);
        Assert.Equal(4u, error.ExpectedAbi);
        Assert.Equal(actualAbi, error.ActualAbi);
    }
}
