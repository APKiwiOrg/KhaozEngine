#if PACKED_GPU_WINDOW
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Qualification;
using KhaozEngine.Probes.MetalWindow;
using KhaozEngine.Probes.WindowSystem;
using KhaozEngine.Windowing;

namespace KhaozEngine.Smoke.GpuStartup;

internal sealed partial record PackedRuntimeEvidence
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PackedWindowEvidence? Window { get; init; }
}

internal static class PackedWindowProgram
{
    internal static int Run(string version, string path)
    {
        var startup = CandidateStartup.RegisterPinned();
        startup.RequireRegisteredProvider();
        string? requested = WindowRoute.RequestedHost(Environment.GetEnvironmentVariable("KE_WINDOW_PROVIDER"));
        return Exercise(startup.OpenWindow(Create), _ => requested, version, path);
    }

    internal static AppWindow Create() => new("Packed GPU qualification", PackedWindowFrames.InitialWidth,
        PackedWindowFrames.InitialHeight, PresentMode.Vsync, FrameCap.Hz(60), focusOnLaunch: false);

    /// <summary>Draws, resizes and closes the opened window and writes its receipt. The caller names the host it has to be on.</summary>
    internal static int Exercise(StartupResult<AppWindow> result, Func<WindowRoute, string?> requested, string version, string path)
    {
        var report = result.Report;
        if (result.Host is not { } window || report.Started is not { } started)
        {
            PackedGpuProgram.Write(path, report, PackedRuntimeEvidence.Read(version, null, null, false));
            return 2;
        }

        var device = window.GpuDevice;
        var evidence = new PackedWindowEvidence(window.WindowHandleKind == GpuWindowKind.Cocoa);
        var validation = started.Validation;
        PackedWindowsVulkan? windows = null;
        try
        {
            var opened = new WindowRoute(PlatformWindow.Host(window), PlatformWindow.Route(window));
            (evidence.WindowHost, evidence.WindowRoute) = opened;
            if (!opened.Serves(requested(opened), candidate: true))
                throw new InvalidOperationException($"The window opened on the {opened.Host} host by {opened.Route}.");
            evidence.Session = PackedWindowSession.Read(window);
            if (OperatingSystem.IsWindows())
            {
                var driver = Path.GetFileName(Environment.GetEnvironmentVariable("KE_PACKED_WINDOW_DRIVER"));
                if (string.IsNullOrEmpty(driver)) throw new InvalidOperationException("The Windows window cell requires an ICD.");
                windows = PackedWindowsVulkan.Read(validation.ApiArmed, driver);
            }
            if (OperatingSystem.IsLinux()) evidence.LinuxVulkan = PackedLinuxVulkan.Read();
            if (device is CppMetalDevice metal)
            {
                evidence.MetalAppleFamily = metal.ObservedIdentity.AppleFamily;
                evidence.MetalRegistryId = metal.ObservedIdentity.RegistryId;
            }

            var frames = new PackedWindowFrames(window);
            evidence.Frames = frames.Frames;
            frames.Run();
            if (device.Diagnostics.DeviceLossReason is not null)
                throw new InvalidOperationException("The window device reported loss.");
        }
        catch (Exception error) { evidence.Failure = RecordFailure(error); }
        finally
        {
            try { validation = StartupValidation.Read(device); }
            catch (Exception error) { evidence.Failure ??= RecordFailure(error); }
            try
            {
                if (OperatingSystem.IsMacOS()) CocoaOwnerClose.Finish(window, window.ServiceWindow);
                else window.Dispose();
            }
            catch (Exception error) { evidence.CloseFailure = RecordFailure(error); }
            evidence.WindowClosed = window.IsDisposed;
            evidence.DeviceClosed = ((INativeGpuToken)device).NativeToken == 0;
            validation = validation.AfterClose(device);
        }

        report = report with { Started = started with { Validation = validation } };
        var runtime = PackedRuntimeEvidence.Read(version, null, windows, evidence.DeviceClosed && evidence.WindowClosed);
        PackedGpuProgram.Write(path, report, runtime with { Window = evidence });
        return runtime.Disposed && evidence.Failure is null && evidence.CloseFailure is null && validation.MeetsRequest ? 0 : 1;
    }

    static string RecordFailure(Exception error)
    {
        Console.Error.WriteLine(error);
        return error.GetType().Name;
    }
}

internal sealed class PackedWindowEvidence(bool cocoa)
{
    public string Mode => "framework-dependent-jit";
    public string DisplayedPresentation => cocoa ? "pending-physical-witness"
        : Frames.Count == 2 ? "queue-accepted" : "unverified";
    public SortedDictionary<string, string> Environment { get; } = PlayerStart.Variables(System.Environment.GetEnvironmentVariables());
    public string? WindowHost { get; set; }
    public string? WindowRoute { get; set; }
    public PackedWindowSession? Session { get; set; }
    public PackedLinuxVulkan? LinuxVulkan { get; set; }
    public int? MetalAppleFamily { get; set; }
    public ulong? MetalRegistryId { get; set; }
    public List<PackedWindowFrame> Frames { get; set; } = [];
    public bool DeviceClosed { get; set; }
    public bool WindowClosed { get; set; }
    public string? Failure { get; set; }
    public string? CloseFailure { get; set; }
}
#endif
