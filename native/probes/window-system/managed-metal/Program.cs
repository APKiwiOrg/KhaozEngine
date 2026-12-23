using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Metal.Internal.ObjC;
using KhaozEngine.Probes.WindowSystem;

namespace KhaozEngine.Probes.MetalWindow;

sealed class SmokeReceipt(string provider, string scenario)
{
    public string Os { get; } = RuntimeInformation.OSDescription;
    public string Architecture { get; } = RuntimeInformation.ProcessArchitecture.ToString();
    public string Provider { get; } = provider;
    public string Scenario { get; } = scenario;
    public string? ActualProvider { get; set; }
    public string? WindowHost { get; set; }
    public string? WindowRoute { get; set; }
    public string? Gpu { get; set; }
    public ulong RegistryId { get; set; }
    public NativeImage? LoadedNative { get; set; }
    public SortedDictionary<string, AssemblyIdentity>? Assemblies { get; set; }
    public string? DebugSetting { get; } = Environment.GetEnvironmentVariable("MTL_DEBUG_LAYER");
    public string? DeviceClass { get; set; }
    public bool DebugDevice { get; set; }
    public CocoaLayerConfiguration? LayerConfiguration { get; set; }
    public bool Passed { get; set; }
    public string Stage { get; set; } = "startup";
    public string? Error { get; set; }
    public string? BackingTransition { get; set; }
    public CocoaPresentationState? VisibilityGateSample { get; set; }
    public CocoaDrawableState? LastObservedDrawable { get; set; }
    public List<SettleObservation> Settles { get; } = [];
    public List<FrameObservation> Frames { get; } = [];
    public List<PresentTimeFrame> PresentTimes { get; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PresentTimeSettings? Diagnostic { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? LayerTrace { get; set; }
    public string? DiagnosticCloseError { get; set; }
    public List<object> Close { get; } = [];
}

static class Program
{
    internal static string? RequestedHost => WindowRoute.RequestedHost(Environment.GetEnvironmentVariable("KE_WINDOW_PROVIDER"));

    static int Main(string[] args)
    {
        if (!SmokeArguments.TryParse(args, out var options))
        {
            Console.Error.WriteLine("Usage: MetalWindowSmoke cpp|managed retina-resize|in-flight-close|present-times RECEIPT_DIRECTORY");
            Console.Error.WriteLine("Options for present-times only [--no-capture] [--validation-off]");
            return 2;
        }
        if (options.ValidationOff && !options.MatchesValidationSetting(Environment.GetEnvironmentVariable("MTL_DEBUG_LAYER")))
        {
            Console.Error.WriteLine("Unset MTL_DEBUG_LAYER before running present-times with --validation-off.");
            return 2;
        }
        if (!OperatingSystem.IsMacOS())
        {
            Console.Error.WriteLine("The Metal window smoke requires physical macOS.");
            return 2;
        }
        return Run(options);
    }

    [SupportedOSPlatform("macos")]
    static int Run(SmokeArguments options)
    {
        Directory.CreateDirectory(options.Directory);
        string path = Path.Combine(options.Directory, options.ReceiptName);
        var receipt = new SmokeReceipt(options.Provider, options.Scenario) { Diagnostic = options.Diagnostic };
        ReceiptFile.Save(path, receipt);
        using var timeout = new Timer(_ =>
        {
            Console.Error.WriteLine($"The Metal window smoke stalled. See the last checkpoint in {path}.");
            Environment.Exit(1);
        }, null, TimeSpan.FromSeconds(90), Timeout.InfiniteTimeSpan);
        try
        {
            using var pool = ObjCAutoreleasePool.Enter();
            MetalWindow.Require(options.MatchesValidationSetting(receipt.DebugSetting), "MTL_DEBUG_LAYER=1 must be armed before launch.");
            MetalWindow.Require(RequestedHost is not null, "Select the window host with KE_WINDOW_PROVIDER=silk or native.");
            receipt.LoadedNative = NativeImage.Read();
            if (options.Provider == "cpp")
                GpuBackendProviders.Register(GpuBackendKind.MetalNative, new CppMetalProvider());
            else
                KhaozEngineMetal.Register();

            void Checkpoint(string stage)
            {
                receipt.Stage = stage;
                ReceiptFile.Save(path, receipt);
            }
            if (options.IsDiagnostic)
                MetalPresentTimes.Run(receipt, Checkpoint);
            else
            {
                var smoke = new MetalWindowScenarios(receipt, Checkpoint);
                if (options.Scenario == "retina-resize") smoke.RetinaResize();
                else smoke.InFlightClose();
            }
            receipt.Stage = "complete";
            receipt.Passed = true;
            return 0;
        }
        catch (Exception error)
        {
            receipt.Error = error.ToString();
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            receipt.Assemblies = AssemblyIdentity.ReadLoaded(typeof(Program).Assembly);
            ReceiptFile.Save(path, receipt);
            Console.WriteLine(path);
        }
    }
}
