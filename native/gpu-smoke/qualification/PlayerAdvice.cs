using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu.Vulkan;

namespace KhaozEngine.Gpu.Qualification;

/// <summary>The one console line that says why a run does not count and what to do.</summary>
public static class PlayerAdvice
{
    const string Report = "Send showcase.json and this text to the engine team.";
    const string UpdateDriver = "Install the current graphics driver from the maker of the GPU, restart Windows and start the player again.";
    const string UnpackAgain = "Unpack the complete player into an empty folder and use the command of the same build.";

    /// <summary>The refusal's family and reason, as the receipt names them.</summary>
    public static string Name(StartupRefusal refusal) => refusal switch
    {
        VulkanStartupRefusal vulkan => $"{refusal.Family}.{vulkan.Reason}",
        VulkanDriverStartupRefusal driver => $"{refusal.Family}.{driver.Reason}",
        NativeStartupRefusal native => $"{refusal.Family}.{native.Reason}",
        WindowStartupRefusal window => $"{refusal.Family}.{window.Reason}",
        WindowHandleStartupRefusal handle => $"{refusal.Family}.{handle.Reason}",
        StockDefaultRefusal stock => $"{refusal.Family}.{stock.Device}",
        _ => refusal.Family,
    };

    /// <summary>Describes the failure that ended a run, with the startup refusal behind it when there is one.</summary>
    public static string For(Exception error, StartupRefusal? startup = null) => OneLine(error switch
    {
        PlayerException { Reason: PlayerRefusal.Startup } when startup is not null => For(startup),
        PlayerException refusal => For(refusal),
        StockStartupException { Reason: StockStartupRefusal.BackendPinned } pinned
            => $"{GpuBackendSelector.EnvVarName}={pinned.Pin} is set, and this run needs it unset. {Remove([GpuBackendSelector.EnvVarName])}",
        StockStartupException registered
            => $"The player registered {registered.Provider} for {registered.Backend} before the engine chose. {Report}",
        _ => $"The player stopped with {error.GetType().Name}: {error.Message} {Report}",
    });

    static string For(StartupRefusal refusal) => refusal switch
    {
        VulkanStartupRefusal { Reason: VulkanBackendCreationRefusal.NativeLibraryUnavailable } or NativeStartupRefusal
            or WindowStartupRefusal { Cause: not null }
            => $"The engine's own library khaoz_native.dll did not load ({Name(refusal)}). {UnpackAgain}",
        VulkanStartupRefusal { Reason: VulkanBackendCreationRefusal.DriverMissing }
            => $"Windows has no graphics driver with a Vulkan device ({Name(refusal)}). {UpdateDriver}",
        VulkanStartupRefusal { Reason: VulkanBackendCreationRefusal.DriverTooOld } old
            => $"The graphics driver is older than Vulkan 1.3 ({Name(refusal)}). Found: {Missing(old)}. {UpdateDriver} "
                + "If the newest driver is refused too, this graphics card cannot run the engine.",
        VulkanStartupRefusal vulkan
            => $"Vulkan did not start ({Name(refusal)}). Missing: {Missing(vulkan)}. {UpdateDriver}",
        VulkanDriverStartupRefusal driver
            => $"The graphics driver refused {driver.Call} with {driver.ResultToken}. {UpdateDriver}",
        StockDefaultRefusal stock => $"The engine opened {stock.Device} and not its own C++ device. {Report}",
        _ => $"The window did not open ({Name(refusal)}). {Report}",
    };

    static string Missing(VulkanStartupRefusal refusal)
        => refusal.MissingRequirement?.TrimEnd('.') ?? refusal.RequiredExtension
            ?? string.Join(", ", (refusal.CandidateNames ?? []).Zip(refusal.CandidateRejections ?? [], (name, why) => $"{name}: {why}"));

    static string For(PlayerException refusal) => refusal.Reason switch
    {
        PlayerRefusal.WindowVariableMismatch => $"{refusal.Subject}, and the window host of this run needs {refusal.Expected}. "
            + $"Set it with: $env:{refusal.Variables[0]} = '{refusal.Expected}'",
        _ when refusal.Variables.Count > 0 => $"{refusal.Subject} is set, and this run needs it unset. {Remove(refusal.Variables)}",
        PlayerRefusal.Arguments => $"The argument {refusal.Subject} is missing, repeated, unknown or has a wrong value. "
            + $"Start the player with: KhaozEngine.Showcase.exe {PlayerStart.Usage}",
        PlayerRefusal.Platform => "The player needs 64-bit Windows on an x64 processor.",
        PlayerRefusal.Manifest or PlayerRefusal.Package or PlayerRefusal.RuntimeFile or PlayerRefusal.ManagedLoad or PlayerRefusal.NativeLoad
            => $"{refusal.Subject} does not match this build. {UnpackAgain}",
        PlayerRefusal.TestLoader => $"{refusal.Subject} is not the Vulkan loader of Windows. "
            + "Remove KHAOZ_NATIVE_VULKAN_LOADER and any vulkan-1.dll beside the player.",
        PlayerRefusal.SoftwareAdapter => $"The player ran on {refusal.Subject}, which is not the graphics card. "
            + $"Sign in at the machine itself. {UpdateDriver}",
        PlayerRefusal.FeatureFloor or PlayerRefusal.AdapterKey or PlayerRefusal.DriverUuid or PlayerRefusal.InstanceFeatures
            or PlayerRefusal.DriverVersion
            => $"The graphics driver does not report what the check needs ({refusal.Reason}: {refusal.Subject}). {UpdateDriver}",
        _ => $"The run stopped with {refusal.Reason}: {refusal.Subject}. Start the player again. If it stops there again: {Report}",
    };

    static string Remove(IReadOnlyList<string> variables)
        => $"Remove it with: Remove-Item {string.Join(", ", variables.Select(name => "Env:" + name))}";

    static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
