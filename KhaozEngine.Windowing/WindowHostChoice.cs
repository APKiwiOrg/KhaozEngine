using System;
using KhaozEngine.Native.Interop;
using KhaozEngine.Platform;

namespace KhaozEngine.Windowing;

internal enum WindowHost { Silk, Sdl }

/// <summary>The window host that KE_WINDOW_PROVIDER and the platform select, or the value that names none.</summary>
internal readonly record struct WindowHostChoice(WindowHost? Host, string? UnknownValue = null)
{
    const string Variable = "KE_WINDOW_PROVIDER";
    internal const string WayBack = "Set " + Variable + "=silk to open the window on the Silk host.";

    // STOCK_HOST in scripts/packed_gpu_window.py names the same host.
    const WindowHost Stock = WindowHost.Silk;

    static readonly Lazy<WindowHostChoice> Process = new(Read);

    /// <summary>The choice for a new window, which the first one fixes for the process.</summary>
    internal static WindowHostChoice ForWindow => Process.Value;

    /// <summary>The host for a new window, with the parent console attached first so that a WinExe's terminal shows a refusal.</summary>
    internal static WindowHost RequireForWindow()
    {
        WindowsConsole.EnsureParentConsoleAttached();
        return ForWindow.Require();
    }

    /// <summary>The choice as it stands, without fixing it.</summary>
    internal static WindowHostChoice Current => Process.IsValueCreated ? Process.Value : Read();

    /// <summary>The choice for a variable value and the RID whose native library this process would load, if any.</summary>
    internal static WindowHostChoice From(string? value, string? assetRid, WindowHost stock = Stock) =>
        value?.Trim().ToLowerInvariant() switch
        {
            null or "" => new(NativeLibraryGate.ShipsFor(assetRid) ? stock : WindowHost.Silk),
            "native" => new(WindowHost.Sdl),
            "silk" => new(WindowHost.Silk),
            _ => new(null, value),
        };

    /// <summary>The chosen host, or the refusal of a value that names none.</summary>
    internal WindowHost Require() => Host ?? throw new NativeWindowException(WindowPlatformFailureReason.UnknownProvider,
        $"{Variable}='{UnknownValue}' names no window host. Set it to native or silk, or leave it unset.")
    {
        RequestedProvider = UnknownValue,
    };

    static WindowHostChoice Read() => From(Environment.GetEnvironmentVariable(Variable), NativeRuntimeRid.CurrentAssetRid);
}
