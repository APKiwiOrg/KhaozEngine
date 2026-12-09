using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class BackendUnavailableTests
{
    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void WorldCreationRequiresEvidenceRecordSupport(bool supported) =>
        CheckEvidenceSupport(supported ? null : khaoz_leaf_record_kind.KHAOZ_RECORD_LIVE_LEAF_EVIDENCE);

    [Theory, Trait("Category", "Native")]
    [InlineData((int)khaoz_leaf_record_kind.KHAOZ_RECORD_LEAF_EVIDENCE)]
    [InlineData((int)khaoz_leaf_record_kind.KHAOZ_RECORD_REBASE_LEAF_EVIDENCE)]
    [InlineData((int)khaoz_record_kind.KHAOZ_RECORD_LIVE_ORIGIN)]
    public void WorldCreationRequiresTickAndPreviewEvidence(int missing) =>
        CheckEvidenceSupport((khaoz_leaf_record_kind)missing);

    private static unsafe void CheckEvidenceSupport(khaoz_leaf_record_kind? missing)
    {
        JoltPhysicsWorld Create() => JoltPhysicsWorld.Create(JoltWorldOptions.Default,
            (bool shape, uint kind, void* destination, int status, ref khaoz_counts counts) =>
                !shape && kind == (uint?)missing
                    ? (int)khaoz_status_code.KHAOZ_ERROR_UNSUPPORTED : status);

        if (missing.HasValue)
        {
            var refusal = Assert.Throws<PhysicsBackendUnavailableException>(() =>
            {
                using var world = Create();
            });
            Assert.Equal(PhysicsBackendUnavailableReason.MissingEvidenceRecords, refusal.Reason);
            Assert.Equal(RuntimeInformation.RuntimeIdentifier, refusal.RuntimeIdentifier);
            Assert.Equal(KhaozNative.KHAOZ_NATIVE_ABI_VERSION, refusal.ExpectedAbi);
            Assert.Equal(refusal.ExpectedAbi, refusal.ActualAbi);
            return;
        }

        using var control = Create();
        control.Step(1f / 60);
        Assert.NotEqual(0UL, control.CompletedTick);
    }

    [NativeTheory]
    [InlineData("missing", null)]
    [InlineData("stale", "khaoz_native_stale_abi_fixture")]
    [InlineData("missing-export", "khaoz_native_world_partial_fixture")]
    [InlineData("current", "khaoz_native")]
    public async Task PhysicsLibraryLoadingRequiresACompatibleAsset(string scenario, string? library)
    {
        DirectoryInfo probe = Directory.CreateTempSubdirectory("ke-physics-loader-");
        try
        {
            string nativeFile = LibraryFileName("khaoz_native");
            foreach (string source in Directory.EnumerateFiles(AppContext.BaseDirectory))
            {
                string name = Path.GetFileName(source);
                if (name != nativeFile)
                    File.Copy(source, Path.Combine(probe.FullName, name));
            }

            if (library is not null)
            {
                string source = library == "khaoz_native" ? AppContext.BaseDirectory
                    : Path.Combine(AppContext.BaseDirectory, "NativeTestAssets");
                string native = probe.CreateSubdirectory(Path.Combine("runtimes",
                    RuntimeInformation.RuntimeIdentifier, "native")).FullName;
                File.Copy(Path.Combine(source, LibraryFileName(library)), Path.Combine(native, nativeFile));
            }

            await RunChild(probe, scenario);
        }
        finally
        {
            probe.Delete(recursive: true);
        }
    }

    private static async Task RunChild(DirectoryInfo probe, string scenario)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = probe.CreateSubdirectory("working").FullName,
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.Environment.Remove("LD_LIBRARY_PATH");
        start.Environment.Remove("DYLD_LIBRARY_PATH");
        start.Environment.Remove("DYLD_FALLBACK_LIBRARY_PATH");
        start.ArgumentList.Add(Path.Combine(probe.FullName, typeof(BackendUnavailableTests).Assembly.GetName().Name + ".dll"));
        start.ArgumentList.Add(scenario);

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using Process child = Process.Start(start) ?? throw new InvalidOperationException("The physics loader probe did not start.");
        Task<string> error = child.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await child.WaitForExitAsync(timeout.Token);
            Assert.True(child.ExitCode == 0, $"The physics loader probe exited {child.ExitCode}. {await error}");
        }
        catch (OperationCanceledException)
        {
            if (!child.HasExited)
                child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
            throw;
        }
    }

    private static string LibraryFileName(string name) => OperatingSystem.IsWindows() ? name + ".dll"
        : OperatingSystem.IsMacOS() ? "lib" + name + ".dylib" : "lib" + name + ".so";

    public static int Main(string[] args)
    {
        if (args.Length != 1)
            return 2;

        const uint abi = KhaozNative.KHAOZ_NATIVE_ABI_VERSION;
        if (args[0] == "current")
        {
            using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
            world.Step(1f / 60);
            Assert.NotEqual(0UL, world.CompletedTick);
            Assert.Equal(abi, KhaozNative.khaoz_native_abi_version());
        }
        else
        {
            (PhysicsBackendUnavailableReason reason, uint? actualAbi) = args[0] switch
            {
                "missing" => (PhysicsBackendUnavailableReason.LoadFailed, (uint?)null),
                "stale" => (PhysicsBackendUnavailableReason.AbiMismatch, abi - 1),
                "missing-export" => (PhysicsBackendUnavailableReason.MissingExport, abi),
                _ => throw new ArgumentException("Unknown physics loader fixture.", nameof(args)),
            };
            var refusal = Assert.Throws<PhysicsBackendUnavailableException>(() => JoltPhysicsWorld.Create(JoltWorldOptions.Default));
            Assert.Equal(reason, refusal.Reason);
            Assert.Equal(RuntimeInformation.RuntimeIdentifier, refusal.RuntimeIdentifier);
            Assert.Equal(abi, refusal.ExpectedAbi);
            Assert.Equal(actualAbi, refusal.ActualAbi);
        }

        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(),
            assembly => assembly.GetName().Name == "KhaozEngine.Physics.Bepu");
        return 0;
    }
}
