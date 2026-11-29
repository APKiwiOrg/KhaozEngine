using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    const uint ExpectedAbi = 6;

    [NativeTheory]
    [InlineData("missing")]
    [InlineData("stale")]
    [InlineData("missing-pipeline-export")]
    [InlineData("missing-driver-loader")]
    public async Task CandidateNativeAssetRefusalsCarryTheirIdentifiers(string scenario)
    {
        string rid = RuntimeInformation.RuntimeIdentifier;
        string native = NativeFileName("khaoz_native");
        DirectoryInfo probe = Directory.CreateTempSubdirectory("ke-gpu-native-");
        try
        {
            foreach (string source in Directory.EnumerateFiles(AppContext.BaseDirectory))
            {
                string name = Path.GetFileName(source);
                if (name != native)
                    File.Copy(source, Path.Combine(probe.FullName, name));
            }

            string? asset = scenario switch
            {
                "missing" => null,
                "stale" => FixturePath("KE_GPU_STALE_NATIVE_LIBRARY"),
                "missing-pipeline-export" => FixturePath("KE_GPU_PARTIAL_NATIVE_LIBRARY"),
                "missing-driver-loader" => Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", native),
                _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
            };
            if (asset is not null)
                File.Copy(asset, Path.Combine(probe.CreateSubdirectory(Path.Combine("runtimes", rid, "native")).FullName, native));

            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            using Process process = Process.Start(ProbeStartInfo(probe, scenario))
                ?? throw new InvalidOperationException("The candidate loader probe did not start.");
            Task<string> error = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                Assert.True(process.ExitCode == 0, $"The candidate loader probe exited {process.ExitCode}. {await error}");
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                throw;
            }
        }
        finally
        {
            probe.Delete(recursive: true);
        }
    }

    static ProcessStartInfo ProbeStartInfo(DirectoryInfo probe, string scenario)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = probe.CreateSubdirectory("working").FullName,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.Environment.Remove("LD_LIBRARY_PATH");
        start.Environment.Remove("DYLD_LIBRARY_PATH");
        start.Environment.Remove("DYLD_FALLBACK_LIBRARY_PATH");
        start.Environment["KHAOZ_NATIVE_VULKAN_LOADER"] = Path.Combine(probe.FullName, "missing-system-loader");
        start.ArgumentList.Add(Path.Combine(probe.FullName, typeof(CandidateTests).Assembly.GetName().Name + ".dll"));
        start.ArgumentList.Add(scenario);
        return start;
    }

    static string FixturePath(string variable)
        => Environment.GetEnvironmentVariable(variable) ?? throw new InvalidOperationException($"{variable} is required.");

    static string NativeFileName(string name) => OperatingSystem.IsWindows() ? name + ".dll"
        : OperatingSystem.IsMacOS() ? "lib" + name + ".dylib" : "lib" + name + ".so";

    public static int Main(string[] args)
    {
        if (args.Length != 1) return 2;
        var provider = KhaozEngineVulkan.CreateCandidate();
        var error = Assert.Throws<VulkanBackendCreationUnsupportedException>(() => provider.CreateHeadless());
        if (args[0] == "missing-driver-loader")
        {
            Assert.Equal(VulkanBackendCreationRefusal.LoaderUnavailable, error.Reason);
            Assert.Equal("GpuBackendSelector.IsBackendSupported", error.Probe);
            Assert.Equal(typeof(DllNotFoundException), error.LoaderExceptionType);
            return 0;
        }

        Assert.Equal(VulkanBackendCreationRefusal.NativeLibraryUnavailable, error.Reason);
        Assert.Equal(RuntimeInformation.RuntimeIdentifier, error.RuntimeIdentifier);
        Assert.Equal(ExpectedAbi, error.ExpectedAbi);
        Assert.Equal(args[0] switch
        {
            "missing" => (uint?)null,
            "stale" => ExpectedAbi - 1,
            "missing-pipeline-export" => ExpectedAbi,
            _ => throw new ArgumentOutOfRangeException(nameof(args)),
        }, error.ActualAbi);
        return 0;
    }
}
