using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static KhaozEngine.Native.Interop.khaoz_gpu_window_instance_feature;

namespace KhaozEngine.Gpu.Qualification;

/// <summary>The rules a packed player start has to meet before its run can count.</summary>
public static class PlayerStart
{
    const string WindowVariable = "KE_WINDOW_PROVIDER";
    const string DriverVersionPrefix = "VkPhysicalDeviceProperties.driverVersion=";

    static readonly string[] Arguments = ["--profile", "--window-host", "--engine-commit", "--native-package",
        "--package-sha256", "--manifest-sha256", "--player-sha256"];

    // The variable's value for each run. A stock run leaves the window host to the engine.
    static readonly Dictionary<string, string?> WindowHosts = new() { ["stock"] = null, ["silk"] = "silk", ["sdl"] = "native" };

    /// <summary>The arguments a player needs.</summary>
    public static string Usage => "--profile hardware|hosted-lavapipe --window-host " + string.Join('|', WindowHosts.Keys)
        + string.Concat(Arguments.Skip(2).Select(name => $" {name} <value>"));

    /// <summary>Reads the arguments, each of them exactly once.</summary>
    public static Dictionary<string, string> Parse(string[] args)
    {
        var values = new Dictionary<string, string>();
        for (int i = 0; i < args.Length; i += 2)
            Require(Arguments.Contains(args[i]) && i + 1 < args.Length && values.TryAdd(args[i], args[i + 1]),
                PlayerRefusal.Arguments, args[i]);
        foreach (string name in Arguments) Require(values.ContainsKey(name), PlayerRefusal.Arguments, name);
        Require(values["--profile"] is "hardware" or "hosted-lavapipe", PlayerRefusal.Arguments, "--profile");
        Require(WindowHosts.ContainsKey(values["--window-host"]), PlayerRefusal.Arguments, "--window-host");
        return values;
    }

    /// <summary>Every set engine and Vulkan variable. Windows ignores the case of a name, so the names come in upper case.</summary>
    public static SortedDictionary<string, string> Variables(IDictionary environment)
    {
        var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in environment)
        {
            string name = ((string)entry.Key).ToUpperInvariant();
            if (name.StartsWith("KE_", StringComparison.Ordinal) || name.StartsWith("VK_", StringComparison.Ordinal))
                found[name] = (string?)entry.Value ?? "";
        }
        return found;
    }

    /// <summary>Refuses a hardware run with any engine variable except the one that names its window host.</summary>
    public static void RequireNoEngineVariables(string windowHost, IReadOnlyDictionary<string, string> variables)
        => RequireUnset(PlayerRefusal.EngineVariableSet, variables, name => name.StartsWith("KE_", StringComparison.Ordinal)
            && (name != WindowVariable || WindowHosts[windowHost] is null));

    /// <summary>Refuses a window variable in a stock run and any other value than the named host's in the other runs.</summary>
    public static void RequireWindowVariable(string windowHost, IReadOnlyDictionary<string, string> variables)
    {
        if (WindowHosts[windowHost] is not { } expected)
            RequireUnset(PlayerRefusal.WindowVariableSet, variables, name => name == WindowVariable);
        else if (variables.GetValueOrDefault(WindowVariable) is var actual && actual != expected)
            throw new PlayerException(PlayerRefusal.WindowVariableMismatch,
                actual is null ? $"{WindowVariable} is unset" : $"{WindowVariable}={actual}")
            { Variables = [WindowVariable], Expected = expected };
    }

    /// <summary>Refuses a run when one of the variables is set that the rule selects.</summary>
    internal static void RequireUnset(PlayerRefusal reason, IReadOnlyDictionary<string, string> variables, Func<string, bool> rule)
    {
        string[] names = [.. variables.Keys.Where(rule)];
        if (names.Length > 0)
            throw new PlayerException(reason, string.Join(", ", names.Select(name => $"{name}={variables[name]}"))) { Variables = names };
    }

    /// <summary>Refuses an adapter without the driver facts that the receipt check demands.</summary>
    public static void RequireDriverFacts(StartupDeviceIdentity adapter, bool hosted)
    {
        const uint platforms = (uint)(KHAOZ_GPU_WINDOW_INSTANCE_SURFACE | KHAOZ_GPU_WINDOW_INSTANCE_WIN32
            | KHAOZ_GPU_WINDOW_INSTANCE_XLIB | KHAOZ_GPU_WINDOW_INSTANCE_WAYLAND);
        const uint win32 = (uint)(KHAOZ_GPU_WINDOW_INSTANCE_SURFACE | KHAOZ_GPU_WINDOW_INSTANCE_WIN32);

        Require(adapter.Vulkan?.Presentation is { DriverId: not 0, GraphicsQueue: not uint.MaxValue, PresentQueue: not uint.MaxValue }
            && adapter.Name.Length > 0, PlayerRefusal.FeatureFloor, adapter.Name);
        var vulkan = adapter.Vulkan!;
        var presentation = vulkan.Presentation!;
        Require(vulkan.AdapterKey.StartsWith("uuid:", StringComparison.Ordinal), PlayerRefusal.AdapterKey, vulkan.AdapterKey);
        Require(!string.IsNullOrEmpty(presentation.DriverUuid), PlayerRefusal.DriverUuid, adapter.Name);
        Require((presentation.InstanceFeatures & platforms) == win32, PlayerRefusal.InstanceFeatures, $"{presentation.InstanceFeatures}");
        Require(hosted || vulkan.Driver.StartsWith(DriverVersionPrefix, StringComparison.Ordinal)
            && uint.TryParse(vulkan.Driver.AsSpan(DriverVersionPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out uint version)
            && version != 0, PlayerRefusal.DriverVersion, vulkan.Driver);
    }

    static void Require(bool condition, PlayerRefusal reason, string subject)
    {
        if (!condition) throw new PlayerException(reason, subject);
    }
}
