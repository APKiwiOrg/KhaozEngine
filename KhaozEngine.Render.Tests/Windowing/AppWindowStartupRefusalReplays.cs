using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;
using KhaozEngine.Platform;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class AppWindowDisposalTests
{
    const string RefusedTitle = "refused startup";

    [NativeTheory]
    [Trait("Issue", "2003")]
    [InlineData("startup-unsupported-rid", null)]
    [InlineData("startup-load-failed", null)]
    [InlineData("startup-abi-mismatch", "khaoz_native_stale_abi_fixture")]
    [InlineData("startup-missing-core-export", "khaoz_native_missing_export_fixture")]
    [InlineData("startup-missing-window-export", "khaoz_native_diagnostics_fixture")]
    [InlineData("startup-missing-metrics-export", "khaoz_native_platform_partial_fixture")]
    [InlineData("startup-provider-missing-export", "khaoz_native_platform_fixture")]
    public Task Native_startup_refusal_names_only_library_failures(string scenario, string? library) =>
        RunWithLibrary(scenario, library);

    internal static void ReplayUnsupportedRid()
    {
        const string rid = "linux-musl-x64";
        // RuntimeInformation caches the host's RUNTIME_IDENTIFIER property on its first read.
        AppContext.SetData("RUNTIME_IDENTIFIER", rid);
        VerifyStartupRefusal(OpenWindow, new(NativeWindowBackendStatus.UnsupportedRid, rid, NativeTestAbi.Current, null));
        Assert.Equal(WindowHost.Silk, StockSdl.Host);
    }

    internal static void ReplayStartupRefusal(NativeWindowBackendStatus status, uint? actualAbi)
    {
        VerifyStartupRefusal(OpenWindow, LibraryFailure(status, actualAbi));
        VerifyStartupRefusal(OpenStockWindow, LibraryFailure(status, actualAbi));
    }

    [NativeTheory]
    [InlineData("host-choice-window")]
    [InlineData("host-choice-scaled")]
    public Task Choosing_a_host_and_refusing_an_unknown_one_loads_no_window_library(string scenario) => Run(scenario, fixture: false);

    internal static void ReplayHostChoice(bool scaled)
    {
        Func<AppWindow> open = scaled ? () => AppWindow.Scaled(RefusedTitle, 64, 48) : OpenWindow;
        const string variable = "KE_WINDOW_PROVIDER";
        foreach (string? value in new[] { null, "silk", "native" })
        {
            Environment.SetEnvironmentVariable(variable, value);
            Assert.NotNull(WindowHostChoice.Current.Host);
        }

        const string unknown = " Sdl3 ";
        Environment.SetEnvironmentVariable(variable, unknown);
        Assert.Null(WindowHostChoice.Current.Host);
        Assert.Equal((0, 0), AppWindow.PrimaryScreenSize());
        Assert.False(WindowsConsole.AttachAttempted);
        VerifyRefused();
        // A WinExe has no console, so the refusal is lost unless the attach came first.
        Assert.True(WindowsConsole.AttachAttempted);

        Environment.SetEnvironmentVariable(variable, "native");
        VerifyRefused();
        Assert.Empty(LoadedImages.Named("khaoz_native", "glfw"));

        Assert.Equal(NativeProbeStatus.Ready, NativeLibraryGate.Probe().Status);
        Assert.Single(LoadedImages.Named("khaoz_native", "glfw"));

        void VerifyRefused()
        {
            var refusal = Assert.Throws<NativeWindowException>(open);
            Assert.Equal(WindowPlatformFailureReason.UnknownProvider, refusal.Reason);
            Assert.Equal(unknown, refusal.RequestedProvider);
        }
    }

    internal static void ReplayMissingMetricsExport()
    {
        BindFixture();
        Attempt();
        Attempt();

        static void Attempt()
        {
            ReplayStartupRefusal(NativeWindowBackendStatus.MissingExport, NativeTestAbi.Current);
            VerifyNoWindowSurvives();
        }
    }

    internal static void ReplayProviderMissingExport()
    {
        BindFixture();
        var failure = new EntryPointNotFoundException();
        Assert.Same(failure, Record.Exception(() => AppWindow.CreateNativeReplayWindow(RefusedTitle, () => throw failure)));
        VerifyNoWindowSurvives();
    }

    static void VerifyNoWindowSurvives()
    {
        Assert.Equal(0u, FindWindow(RefusedTitle));
        Assert.Equal(0u, Initialized());
    }

    static AppWindow OpenWindow() => new(RefusedTitle, 64, 48);

    static WindowHostChoice StockSdl => WindowHostChoice.From(null, NativeRuntimeRid.CurrentAssetRid, WindowHost.Sdl);

    static AppWindow OpenStockWindow() => AppWindow.CreateNativeReplayWindow(RefusedTitle,
        () => throw new UnreachableException(), choice: StockSdl);

    static NativeWindowBackendFailure LibraryFailure(NativeWindowBackendStatus status, uint? actualAbi) =>
        new(status, RuntimeInformation.RuntimeIdentifier, NativeTestAbi.Current, actualAbi);

    static void VerifyStartupRefusal(Func<AppWindow> open, NativeWindowBackendFailure expected)
    {
        var refusal = Assert.Throws<NativeWindowException>(open);
        Assert.Equal(WindowPlatformFailureReason.BackendUnavailable, refusal.Reason);
        Assert.Equal(expected, refusal.BackendFailure);
    }
}
