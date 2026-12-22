using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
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
    }

    internal static void ReplayStartupRefusal(NativeWindowBackendStatus status, uint? actualAbi) =>
        VerifyStartupRefusal(OpenWindow, LibraryFailure(status, actualAbi));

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

    static NativeWindowBackendFailure LibraryFailure(NativeWindowBackendStatus status, uint? actualAbi) =>
        new(status, RuntimeInformation.RuntimeIdentifier, NativeTestAbi.Current, actualAbi);

    static void VerifyStartupRefusal(Func<AppWindow> open, NativeWindowBackendFailure expected)
    {
        var refusal = Assert.Throws<NativeWindowException>(open);
        Assert.Equal(WindowPlatformFailureReason.BackendUnavailable, refusal.Reason);
        Assert.Equal(expected, refusal.BackendFailure);
    }
}
