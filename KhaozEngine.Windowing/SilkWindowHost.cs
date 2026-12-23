using System;
using System.Diagnostics.CodeAnalysis;

namespace KhaozEngine.Windowing;

/// <summary>Whether this program carries the Silk window host, which a trimmed or NativeAOT publish leaves out.</summary>
internal static class SilkWindowHost
{
    const string Switch = "KhaozEngine.Windowing.SilkHost";

    [FeatureSwitchDefinition(Switch)]
    internal static bool IsSupported => !AppContext.TryGetSwitch(Switch, out bool supported) || supported;
}
