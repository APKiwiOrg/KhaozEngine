using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Probes.WindowSystem;
using KhaozEngine.Render3D;
using KhaozEngine.Smoke.GpuStartup;
using KhaozEngine.Windowing;
using static KhaozEngine.Gpu.Qualification.ShowcaseBundle;

namespace KhaozEngine.Gpu.Qualification;

public static class ShowcaseQualification
{
    static ShowcaseBundle? _bundle;
    static AppWindow? _window;
    static StartupReport? _startup;
    static ShowcaseFrames? _frames;
    static object? _vulkan;
    static WindowRoute? _opened;
    static bool _hosted;
    static bool _loopClosed;
    static string _windowHost = "";
    static SortedDictionary<string, string> _variables = [];
    static string _launch = Guid.NewGuid().ToString("N");
    public static string DirectoryPath => Path.Combine(Root, "checks", _launch);

    static string? Env(string key) => Environment.GetEnvironmentVariable(key);

    public static int Run(string[] args, Action play)
    {
        Dictionary<string, string>? loaded = null;
        Dictionary<string, string>? runtimeModules = null;
        List<WorldCapture>? captures = null;
        var errors = new List<PlayerFailure>();
        string? playerSha256 = null;
        bool cleanClose = false;
        string? advice = null;
        try
        {
            _variables = PlayerStart.Variables(Environment.GetEnvironmentVariables());
            Require(OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64
                && RuntimeFeature.IsDynamicCodeSupported, PlayerRefusal.Platform, RuntimeInformation.RuntimeIdentifier);
            var options = PlayerStart.Parse(args);
            _windowHost = options["--window-host"];
            _hosted = options["--profile"] == "hosted-lavapipe";
            if (_hosted)
            {
                Require(Guid.TryParseExact(Env("KE_PACKED_WINDOW_LAUNCH"), "N", out var launch),
                    PlayerRefusal.HostedProfile, "launch");
                _launch = launch.ToString("N");
            }
            CheckEnvironment();
            _bundle = Read(options);
            playerSha256 = options["--player-sha256"];
            loaded = _bundle.VerifyLoads();
            runtimeModules = _bundle.VerifyRuntime();
            StockStartup.RequireUntouched();
            play();
            Require(_loopClosed, PlayerRefusal.Close, "loop");
            Require(_frames is not null, PlayerRefusal.MissingRoom, "3D");
            captures = _frames!.Finish();
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) _bundle.Verify(assembly);
        }
        catch (Exception error)
        {
            string reason = error switch
            {
                PlayerException refusal => refusal.Reason.ToString(),
                StockStartupException refusal => refusal.Reason.ToString(),
                _ => nameof(PlayerRefusal.Startup),
            };
            string? subject = error switch
            {
                PlayerException refusal => refusal.Subject,
                StockStartupException refusal => refusal.Pin ?? $"{refusal.Backend}: {refusal.Provider}",
                _ => error.GetType().FullName,
            };
            if (reason != nameof(PlayerRefusal.ManagedLoad) || _bundle?.RefusedAssembly is null)
                errors.Add(new(reason, subject));
            advice = PlayerAdvice.For(error, _startup?.Refusal);
            Console.Error.WriteLine(error);
        }
        finally
        {
            if (_window is { } window)
            {
                try
                {
                    if (!window.IsDisposed) window.Dispose();
                    cleanClose = window.IsDisposed && ((INativeGpuToken)window.GpuDevice).NativeToken == 0;
                    if (_startup?.Started is { } started)
                    {
                        var validation = started.Validation.AfterClose(window.GpuDevice);
                        _startup = _startup with { Started = started with { Validation = validation } };
                        if (!validation.MeetsRequest) errors.Add(new(nameof(PlayerRefusal.Validation), started.Adapter.Name));
                    }
                }
                catch (Exception error)
                {
                    errors.Add(new(nameof(PlayerRefusal.Close), error.GetType().Name));
                    Console.Error.WriteLine(error);
                }
            }
            if (_window is not null && !cleanClose) errors.Add(new(nameof(PlayerRefusal.Close), "window"));
            Directory.CreateDirectory(DirectoryPath);
            string receipt = Path.Combine(DirectoryPath, "showcase.json");
            var data = new
            {
                schema = 1, profile = _hosted ? "hosted-lavapipe" : "hardware", launch = _launch,
                windowsBuild = Environment.OSVersion.Version.ToString(), runtime = RuntimeInformation.FrameworkDescription,
                rid = RuntimeInformation.RuntimeIdentifier, playerPath = Environment.ProcessPath,
                windowHost = _opened?.Host, windowRoute = _opened?.Route,
                environment = _variables,
                playerSha256, bundle = _bundle, loaded, runtimeModules, windowsVulkan = _vulkan,
                startup = _startup is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(_startup, StartupJson.Default.StartupReport),
                menuSeen = _frames?.MenuSeen, roomEntered = _frames?.RoomEntered, worldFrames = _frames?.WorldFrames, renderers = _frames?.Renderers,
                captures, errors, cleanClose, ownerVerdict = "pending",
            };
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(data, Json);
            if (_bundle?.RefusedAssembly is { } identity)
            {
                errors.Add(new(nameof(PlayerRefusal.ManagedLoad), identity));
                bytes = JsonSerializer.SerializeToUtf8Bytes(data, Json);
            }
            File.WriteAllBytes(receipt, bytes);
            Console.WriteLine(receipt);
            if (errors is [var first, ..])
                Console.Error.WriteLine(advice
                    ?? PlayerAdvice.For(new PlayerException(Enum.Parse<PlayerRefusal>(first.Reason), first.Subject ?? "")));
        }
        return errors.Count == 0 ? 0 : 2;
    }

    static void CheckEnvironment()
    {
        if (!_hosted) PlayerStart.RequireNoEngineVariables(_windowHost, _variables);
        PlayerStart.RequireWindowVariable(_windowHost, _variables);
        Require(Env("KHAOZ_NATIVE_VULKAN_LOADER") is null && !File.Exists(Path.Combine(Root, "vulkan-1.dll")),
            PlayerRefusal.TestLoader, "vulkan-1.dll");
        PlayerStart.RequireUnset(PlayerRefusal.ForcedIcd, _variables, name => name is "VK_ICD_FILENAMES" or "VK_DRIVER_FILES"
            or "VK_ADD_DRIVER_FILES" or "VK_LOADER_DRIVERS_SELECT" or "VK_LOADER_DRIVERS_DISABLE" or "VK_LAYER_PATH"
            or "VK_ADD_LAYER_PATH" or "VK_INSTANCE_LAYERS" or "KE_VULKAN_DEVICE" or "VK_LOADER_LAYERS_ENABLE");
        if (!_hosted) return;

        var room = Env("KE_SHOWCASE_ROOM");
        Require(room == "3D", PlayerRefusal.MissingRoom, room ?? "KE_SHOWCASE_ROOM");
        PlayerStart.RequireUnset(PlayerRefusal.Arguments, _variables, name => name == "KE_MAX_FRAMES");
        Require(Env("KE_RUNTIME_IMAGE_CODEC") is null or "native", PlayerRefusal.RuntimeFile, "KE_RUNTIME_IMAGE_CODEC");
    }

    public static AppWindow Open(Func<AppWindow> create)
    {
        if (!OperatingSystem.IsWindows()) throw new PlayerException(PlayerRefusal.Platform, "Win32");
        Exception? creation = null;
        var result = StockStartup.OpenWindow(() =>
        {
            _bundle!.RequireValidLoads();
            try
            {
                _window = create();
            }
            catch (Exception error)
            {
                creation = error;
                throw;
            }
            Require(_window.Backend == GpuBackendKind.VulkanNative
                && _window.BackendSelection.Source == GpuBackendSource.OsProbe,
                PlayerRefusal.Fallback, $"{_window.Backend} from {_window.BackendSelection.Source}");
            Require(GpuBackendProviders.Require(GpuBackendKind.VulkanNative) is CppVulkanProvider
                && _window.GpuDevice is CppGpuWindowDevice, PlayerRefusal.WrongProvider, _window.GpuDevice.GetType().Name);
            return _window;
        });
        _window = result.Host;
        _startup = result.Report;
        if (_window is null || _startup.Started is not { } started)
            throw new PlayerException(PlayerRefusal.Startup, _startup.Refusal is { } refusal ? PlayerAdvice.Name(refusal) : "window", creation);
        var opened = new WindowRoute(PlatformWindow.Host(_window), PlatformWindow.Route(_window));
        _opened = opened;
        // The receipt check knows the engine's stock host. The player only records it.
        string host = _windowHost == "stock" ? opened.Host : _windowHost;
        Require(opened.Serves(host, candidate: true), PlayerRefusal.WindowHost, $"{opened.Host}/{opened.Route}");
        Require(started.WindowKind == GpuWindowKind.Win32, PlayerRefusal.Fallback, started.WindowKind.ToString() ?? "window");
        var adapter = started.Adapter;
        var presentation = adapter.Vulkan?.Presentation;
        Require(adapter.Software == _hosted, PlayerRefusal.SoftwareAdapter, adapter.Name);
        Require(adapter.Compute && adapter.CompletionFences && adapter.MaxColorAttachments > 0
            && adapter.MaxRenderTexture2DDimension >= 1024
            && presentation is { ApiVersion: >= 4206592, Completion: not null }
            && (!_hosted || presentation.Completion != StartupPresentCompletion.QueueIdle),
            PlayerRefusal.FeatureFloor, adapter.Name);
        PlayerStart.RequireDriverFacts(adapter, _hosted);
        string system = Path.Combine(Environment.SystemDirectory, "vulkan-1.dll");
        if (_hosted)
        {
            Require(presentation!.DriverId == 13 && adapter.Name.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase)
                && started.Validation.ApiArmed, PlayerRefusal.HostedProfile, adapter.Name);
            var images = PackedWindowsVulkan.Read(true, Path.GetFileName(Env("KE_PACKED_WINDOW_DRIVER"))!);
            Require(string.Equals(images.Loader.Path, system, StringComparison.OrdinalIgnoreCase),
                PlayerRefusal.TestLoader, images.Loader.Path);
            _vulkan = images;
        }
        else
        {
            Require(presentation!.DriverId is not (10 or 13), PlayerRefusal.SoftwareAdapter, adapter.Name);
            using var process = Process.GetCurrentProcess();
            var loader = process.Modules.Cast<ProcessModule>().Single(m =>
                string.Equals(m.ModuleName, "vulkan-1.dll", StringComparison.OrdinalIgnoreCase));
            Require(string.Equals(loader.FileName, system, StringComparison.OrdinalIgnoreCase),
                PlayerRefusal.TestLoader, loader.FileName);
            _vulkan = new { loader = new PackedImage(loader.FileName, Hash(loader.FileName)) };
        }
        _frames = new ShowcaseFrames(_window, _hosted);
        return _window;
    }

    sealed record PlayerFailure(string Reason, string? Subject);

    public static void PlanBorderless() => _frames!.PlanBorderless();

    public static bool Update(InputState input, bool menu, bool world, int width, int height) =>
        _frames!.Update(input, menu, world, width, height);

    public static void Rendered(Scene3D scene) => _frames!.Rendered(scene.LastFrameRenderer?.ToString());

    public static void Track(bool pending, string? path, Exception? error) => _frames!.Track(pending, path, error);

    public static void BeforeClose()
    {
        _loopClosed = !_window!.Exists;
        var device = _window.GpuDevice;
        var started = _startup!.Started!;
        _startup = _startup with { Started = started with { Validation = StartupValidation.Read(device) } };
        Require(device.Diagnostics.DeviceLossReason is null, PlayerRefusal.DeviceLoss, started.Adapter.Name);
    }
}
