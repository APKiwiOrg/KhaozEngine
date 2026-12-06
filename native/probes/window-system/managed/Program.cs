using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Windowing;

namespace KhaozEngine.Probes.VulkanWindow;

sealed class SmokeReceipt(string provider)
{
    public string Provider { get; } = provider;
    public string? ActualProvider { get; set; }
    public bool Pinned { get; set; }
    public string? WindowKind { get; set; }
    public int WindowHandleTag { get; set; }
    public string? Minimize { get; set; }
    public object? MinimizeObservation { get; set; }
    public uint Abi => LoadedNative?.Abi ?? 0;
    public NativeImage? LoadedNative { get; set; }
    public VulkanWindowInstanceFeatures? InstanceFeatures { get; set; }
    public VulkanWindowDeviceFeatures? DeviceFeatures { get; set; }
    public uint DriverVersion { get; set; }
    public uint DriverId { get; set; }
    public uint ApiVersion { get; set; }
    public string? DriverUuid { get; set; }
    public string? DeviceUuid { get; set; }
    public uint? GraphicsQueue { get; set; }
    public uint? PresentQueue { get; set; }
    public bool Closed { get; set; }
    public object? Validation { get; set; }
    public SmokeFailure? Error { get; set; }
    public SmokeFailure? CleanupError { get; set; }
    public List<CapturedFrame> Frames { get; } = [];
}

static class Program
{
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    static void Save(string path, SmokeReceipt receipt)
    {
        string staged = path + ".tmp";
        File.WriteAllText(staged, JsonSerializer.Serialize(receipt, Json));
        File.Move(staged, path, overwrite: true);
    }

    static int Main(string[] args)
    {
        bool physical = args is [_, _, _, "--physical"];
        if ((!physical && args.Length != 3) || args.Length < 3 || args[0] is not ("managed" or "cpp")
            || args[1] is not ("X11" or "Wayland" or "Win32"))
        {
            Console.Error.WriteLine("Usage: VulkanWindowSmoke managed|cpp X11|Wayland|Win32 RECEIPT [--physical]");
            return 2;
        }
        var logger = new LoggerOptions { Synchronous = true, MinimumLevel = LogLevel.Warn };
        logger.Sinks.Add(new ConsoleSink());
        Log.Configure(logger);
        var receipt = new SmokeReceipt(args[0]);
        var observed = new ConcurrentBag<VulkanValidationPump>();
        VulkanValidationPump.TestPumps = observed;
        bool minimize = args[1] == "Win32";
        receipt.Minimize = minimize ? "pending" : "unavailable-in-session";
        WindowSmoke? smoke = null;
        string operation = "open";
        VulkanValidationPump? pump = null;
        VulkanGpuDevice? managedDevice = null;
        Exception? cleanupError = null;
        bool layer = false;
        try
        {
            Console.WriteLine("operation=open");
            receipt.LoadedNative = NativeImage.Read();
            if (args[0] == "cpp")
                GpuBackendProviders.Register(GpuBackendKind.VulkanNative, new CppVulkanProvider(qualifyWindows: true));
            else
                KhaozEngineVulkan.Register();

            using (var window = new AppWindow("Vulkan window qualification", 320, 240, PresentMode.Vsync,
                FrameCap.Hz(physical ? 240 : 60), GpuBackendKind.VulkanNative))
            {
                receipt.WindowKind = window.WindowHandleKind.ToString();
                receipt.WindowHandleTag = (int)window.WindowHandleKind;
                receipt.Pinned = window.BackendSelection.WasPinnedByEnvironment
                    && window.Backend == GpuBackendKind.VulkanNative;
                switch (window.GpuDevice)
                {
                    case VulkanGpuDevice managed:
                        managedDevice = managed;
                        receipt.ActualProvider = "managed";
                        var driver = managed.WindowDriver!;
                        receipt.DeviceUuid = driver.DeviceUuid;
                        receipt.DriverUuid = driver.DriverUuid;
                        receipt.DriverVersion = driver.Version;
                        receipt.DriverId = driver.DriverId;
                        receipt.ApiVersion = driver.ApiVersion;
                        receipt.GraphicsQueue = receipt.PresentQueue = managed.GraphicsQueueFamily;
                        receipt.InstanceFeatures = managed.WindowInstanceFeatures;
                        receipt.DeviceFeatures = managed.WindowDeviceFeatures;
                        layer = managed.EnabledValidationPump is not null;
                        break;
                    case CppGpuWindowDevice cpp:
                        receipt.ActualProvider = "cpp";
                        receipt.DeviceUuid = cpp.DiagnosticConfiguration.AdapterKey["uuid:".Length..];
                        receipt.DriverVersion = uint.Parse(cpp.DiagnosticConfiguration.Driver.Split('=')[1],
                            CultureInfo.InvariantCulture);
                        var observation = cpp.ReadPresentationObservation();
                        receipt.GraphicsQueue = observation.graphics_queue_family;
                        receipt.PresentQueue = observation.present_queue_family;
                        ReadOnlySpan<byte> driverUuid = observation.driver_uuid;
                        receipt.DriverUuid = Convert.ToHexStringLower(driverUuid);
                        receipt.DriverId = observation.driver_id;
                        receipt.ApiVersion = observation.api_version;
                        receipt.InstanceFeatures = WindowFeatures.ReadInstance(observation);
                        receipt.DeviceFeatures = WindowFeatures.ReadDevice(observation);
                        layer = cpp.ValidationState.Armed;
                        break;
                }
                pump = observed.SingleOrDefault(p => p.TestPurpose == VulkanTestPurpose.Suite);
                if (!receipt.Pinned || receipt.Provider != receipt.ActualProvider || receipt.WindowKind != args[1])
                    throw new InvalidOperationException("The requested provider and actual window route disagreed.");

                Save(args[2], receipt);
                if (physical)
                {
                    operation = "physical-window";
                    Console.WriteLine("operation=physical-window");
                    new PhysicalWindowSmoke(window).Run();
                }
                else
                {
                    smoke = new(window, receipt, minimize);
                    smoke.Run();
                }
                operation = "close";
                if (physical) Console.WriteLine("operation=close");
                Save(args[2], receipt);
            }
        }
        catch (Exception error)
        {
            if (operation == "close" || error is VulkanResultException
                { Reason: VulkanResultRefusal.PresentationCloseInconclusive })
            {
                operation = "close";
                cleanupError = error;
            }
            else
            {
                receipt.Error = SmokeFailure.FromException(smoke?.Operation ?? operation, error);
            }
            Console.Error.WriteLine(error);
        }
        finally
        {
            if (operation == "close")
            {
                SmokeClose close = SmokeClose.Read(pump?.TestClosed == true, managedDevice, cleanupError);
                receipt.Closed = close.Closed;
                receipt.Error = close.Error;
                receipt.CleanupError = close.CleanupError;
            }
            receipt.Validation = new
            {
                mode = pump?.Mode.ToString(),
                layer = layer ? VulkanValidation.LayerName : null,
                closed = pump?.TestClosed ?? false,
                errors = pump?.ErrorCount
            };
            Save(args[2], receipt);
        }
        return new SmokeClose(receipt.Closed, receipt.Error, receipt.CleanupError).ExitCode;
    }
}
