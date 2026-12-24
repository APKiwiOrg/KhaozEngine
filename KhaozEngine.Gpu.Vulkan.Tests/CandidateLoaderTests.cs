using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Tests.Native;
using Silk.NET.Core.Loader;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    const uint ExpectedAbi = CppNativeExports.ExpectedAbi;

    [NativeTheory]
    [InlineData("missing")]
    [InlineData("stale")]
    [InlineData("missing-pipeline-export")]
    [InlineData("missing-driver-loader")]
    [InlineData("missing-loader-bootstrap")]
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
                "missing-driver-loader" or "missing-loader-bootstrap"
                    => Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", native),
                _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
            };
            if (asset is not null)
                File.Copy(asset, Path.Combine(probe.CreateSubdirectory(Path.Combine("runtimes", rid, "native")).FullName, native));

            await VerifyLoaderProbe(ProbeStartInfo(probe, scenario));
        }
        finally
        {
            probe.Delete(recursive: true);
        }
    }

    [Fact]
    public Task PublishedTestKitIgnoresTheCandidateSelector()
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.Environment["KE_VULKAN_TEST_PROVIDER"] = "candidate";
        start.Environment.Remove("KE_VULKAN_SUITE_EVIDENCE");
        start.ArgumentList.Add(typeof(CandidateTests).Assembly.Location);
        start.ArgumentList.Add("testkit-default");
        return VerifyLoaderProbe(start);
    }

    static async Task VerifyLoaderProbe(ProcessStartInfo start)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using Process process = Process.Start(start)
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
        start.Environment["KHAOZ_NATIVE_VULKAN_LOADER"] = scenario == "missing-loader-bootstrap"
            ? FixturePath("KE_GPU_PARTIAL_NATIVE_LIBRARY") : Path.Combine(probe.FullName, "missing-system-loader");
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
        if (args is ["qualification", var scenario]) return VerifyQualificationRefusal(scenario);
        if (args is ["missing-validation-layer", var host]) return VerifyMissingValidationLayer(host == "ci");
        if (args is ["qualification-headless", var validation]) return VerifyQualificationHeadless(validation == "on");
        if (args is ["window-mixed-adapter-fixture", var expectedAdapter])
            return VerifyWindowFrameFixture(WindowFrameFixture.MixedSoftwareAdapters, device =>
            {
                Assert.Equal(expectedAdapter, device.Capabilities.DeviceName);
                Assert.True(device.Diagnostics.SoftwareAdapter);
            });
        if (args.Length != 1) return 2;
        if (args[0] == ReflectionFreeReport) return VerifyCompilerReportWithoutReflection();
        if (args[0].StartsWith("version-", StringComparison.Ordinal))
            return VerifyInstanceVersion(args[0]);
        if (args[0].StartsWith("texture-probe-", StringComparison.Ordinal))
            return VerifyTextureAdmission(args[0]);
        if (args[0] == "window-frame-fixture")
            return VerifyWindowFrameFixture(WindowFrameFixture.Rendering);
        if (args[0] == "window-capture-fixture")
            return VerifyWindowFrameFixture(WindowFrameFixture.Rendering, VerifyWindowCapture);
        if (args[0] == "window-copy-refusals-fixture")
            return VerifyWindowFrameFixture(WindowFrameFixture.Rendering, VerifyWindowCopyRefusals);
        if (args[0] == "window-present-idle-fixture")
            return VerifyPresentCompletionRoute();
        if (args[0] == "window-pipeline-cache-fixture")
            return VerifyWindowPipelineCache();
        if (args[0] is "window-surface-loss-fixture" or "window-device-loss-fixture")
            return VerifyWindowLoss(wholeDevice: args[0] == "window-device-loss-fixture");
        if (args[0] == "window-close-fixture")
            return VerifyWindowFrameFixture(WindowFrameFixture.HeldAcquire);
        if (args[0] == "window-detach-fixture")
            return VerifyWindowFrameFixture(WindowFrameFixture.DetachAllocationFailure);
        if (args[0] == "testkit-default")
        {
            _ = KhaozEngine.Gpu.TestKit.GpuTestGate.SkipReason();
            Assert.IsType<VulkanBackendProvider>(GpuBackendProviders.Require(GpuBackendKind.VulkanNative));
            return 0;
        }
        var provider = KhaozEngineVulkan.CreateCandidate();
        using (var log = new LogCapture())
        {
            Assert.False(provider.IsSupported());
            Assert.Equal(LogLevel.Info, Assert.Single(log.Entries).Level);
        }
        if (args[0] == "missing-loader-bootstrap")
        {
            AssertMissingLoaderBootstrap(provider);
            return 0;
        }
        if (args[0] == "missing-driver-loader")
        {
            PointSilkAt(FixturePath("KHAOZ_NATIVE_VULKAN_LOADER"));
            var control = MissingLoaderRefusal(new VulkanBackendProvider());
            var candidate = MissingLoaderRefusal(provider);
            Assert.Equal(typeof(FileNotFoundException), control.LoaderExceptionType);
            Assert.Equal(control.LoaderExceptionType, candidate.LoaderExceptionType);
            return 0;
        }

        var error = Assert.Throws<VulkanBackendCreationUnsupportedException>(() => provider.CreateHeadless());
        Assert.Equal(VulkanBackendCreationRefusal.NativeLibraryUnavailable, error.Reason);
        Assert.Equal(RuntimeInformation.RuntimeIdentifier, error.RuntimeIdentifier);
        Assert.Equal(ExpectedAbi, error.ExpectedAbi);
        Assert.Equal(args[0] switch
        {
            "missing" => (uint?)null,
            "stale" => NativeTestAbi.Stale,
            "missing-pipeline-export" => ExpectedAbi,
            _ => throw new ArgumentOutOfRangeException(nameof(args)),
        }, error.ActualAbi);
        var windowed = Assert.Throws<VulkanBackendCreationUnsupportedException>(() =>
            provider.CreateForWindow(new(new(GpuWindowKind.Cocoa, 1), 320, 240, true)));
        Assert.Equal(error.Reason, windowed.Reason);
        Assert.Equal(error.RuntimeIdentifier, windowed.RuntimeIdentifier);
        Assert.Equal(error.ExpectedAbi, windowed.ExpectedAbi);
        Assert.Equal(error.ActualAbi, windowed.ActualAbi);
        return 0;
    }
    static void PointSilkAt(string loader)
        => Assert.IsAssignableFrom<DefaultPathResolver>(PathResolver.Default).Resolvers = [_ => [loader]];

    static VulkanBackendCreationUnsupportedException MissingLoaderRefusal(IGpuBackendProvider provider)
    {
        var error = Assert.Throws<VulkanBackendCreationUnsupportedException>(() => provider.CreateHeadless());
        Assert.Equal(VulkanBackendCreationRefusal.MachineUnsupported, error.Reason);
        Assert.Equal("GpuBackendSelector.IsBackendSupported", error.Probe);
        Assert.StartsWith(VulkanSupportProbe.NoLoaderResolved, error.MissingRequirement);
        Assert.Null(error.DriverPackage);
        Assert.Null(error.LoaderExceptionType);

        var diagnostic = Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(provider);
        var settings = diagnostic.ResolveHeadlessSettings(new(false, false));
        var loader = Assert.Throws<VulkanBackendCreationUnsupportedException>(() => diagnostic.CreateHeadless(settings));
        Assert.Equal(VulkanBackendCreationRefusal.LoaderUnavailable, loader.Reason);
        Assert.Equal(error.Probe, loader.Probe);
        return loader;
    }

    static void AssertMissingLoaderBootstrap(IGpuBackendProvider candidate)
    {
        PointSilkAt(FixturePath("KHAOZ_NATIVE_VULKAN_LOADER"));
        foreach (var provider in new[] { new VulkanBackendProvider(), candidate })
        {
            Assert.False(provider.IsSupported());
            var diagnostic = Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(provider);
            var settings = diagnostic.ResolveHeadlessSettings(new(false, false));
            AssertMissingLoaderCommand(Record.Exception(() =>
            {
                using var device = diagnostic.CreateHeadless(settings).Device;
            }), "vkGetInstanceProcAddr");
            AssertMissingLoaderCommand(Record.Exception(() =>
            {
                using var device = provider.CreateHeadless().Device;
            }), "vkGetInstanceProcAddr");
        }
    }

    static void AssertMissingLoaderCommand(Exception? refusal, string command)
    {
        var error = Assert.IsType<VulkanBackendCreationUnsupportedException>(refusal);
        Assert.Equal(VulkanBackendCreationRefusal.MachineUnsupported, error.Reason);
        Assert.Equal("GpuBackendSelector.IsBackendSupported", error.Probe);
        Assert.Equal($"the Vulkan loader does not expose {command}", error.MissingRequirement);
        Assert.Null(error.LoaderExceptionType);
        Assert.Null(error.DriverPackage);
    }

}
