using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Qualification;
using KhaozEngine.Windowing;

namespace KhaozEngine.Smoke.GpuStartup;

#if !PACKED_GPU_SMOKE || PACKED_GPU_REFUSALS
internal static class Program
{
#if !PACKED_GPU_SMOKE
    static int Main(string[] args)
    {
        if (args is not ["headless" or "window" or "d3d11-warp", _])
        {
            Console.Error.WriteLine("Usage: DesktopGpuStartupSmoke headless|window|d3d11-warp REPORT.json");
            return 1;
        }

        if (args[0] == "d3d11-warp") return WriteWarpControl(args[1]);

        var startup = CandidateStartup.RegisterPinned();
        if (args[0] == "headless")
        {
            using var result = startup.OpenHeadless();
            return Write(args[1], result.Report);
        }

        using var window = startup.OpenWindow(CreateWindow);
        return Write(args[1], window.Report);
    }

    static int Write(string path, StartupReport report)
    {
        using var file = File.Create(path);
        report.Write(file);
        if (report.Started is not { } started) return 2;
        if (started.Validation.MeetsRequest) return 0;
        Console.Error.WriteLine("The graphics startup did not meet the requested validation profile.");
        return 1;
    }

    static int WriteWarpControl(string path)
    {
        using var file = File.Create(path);
        JsonSerializer.Serialize(file, OpenWarpControl(), ControlJson.Default.WarpControlReport);
        return 0;
    }
#endif

    internal static AppWindow CreateWindow()
        => new("GPU startup qualification", 128, 96, PresentMode.Immediate, FrameCap.Uncapped, focusOnLaunch: false);

    internal static WarpControlReport OpenWarpControl()
    {
        if (!OperatingSystem.IsWindows()
            || Environment.GetEnvironmentVariable(GpuBackendSelector.EnvVarName) != "direct3d11-native"
            || Environment.GetEnvironmentVariable("KE_D3D11_ADAPTER") != "warp")
            throw new InvalidOperationException("The Direct3D 11 control requires a Windows WARP pin.");

        GpuBackends.RegisterResolvedIfUnregistered();
        using var context = GpuDeviceContext.CreateHeadless();
        if (context.Selection.Backend != GpuBackendKind.Direct3D11Native || !context.Selection.WasPinnedByEnvironment
            || context.GpuDevice.Backend != GpuBackendKind.Direct3D11Native || context.Diagnostics.SoftwareAdapter != true)
            throw new InvalidOperationException("The Direct3D 11 control did not open a software adapter.");

        return new WarpControlReport(context.AdapterDescription, Software: true);
    }
}

internal sealed record WarpControlReport(string Adapter, bool Software);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WarpControlReport))]
internal partial class ControlJson : JsonSerializerContext;
#endif
