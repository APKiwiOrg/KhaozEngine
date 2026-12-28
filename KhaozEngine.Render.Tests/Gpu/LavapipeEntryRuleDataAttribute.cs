using System;
using System.Collections.Generic;
using System.Reflection;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.TestKit;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Gpu;

/// <summary>A row under the software rule measured on Linux lavapipe, skipped by name on the build that leaves it.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class LavapipeEntryRuleDataAttribute : DataAttribute
{
    const string Reason = "lavapipe with LLVM 21.1.4 on Windows compiles the two temporal entry points further apart than the "
        + "software rule measured on Linux allows. The Linux vulkan-native leg runs this case under that rule. "
        + "The metal-native and direct3d11-native legs compare it bit for bit.";

    static readonly Lazy<string?> s_reason = new(() => SkipReason(OperatingSystem.IsWindows(), DeviceName()));
    readonly object[] _values;

    public LavapipeEntryRuleDataAttribute(params object[] values)
    {
        _values = values;
        if (OperatingSystem.IsWindows() && GpuTestGate.SkipReason() is null) Skip = s_reason.Value;
    }

    public override IEnumerable<object[]> GetData(MethodInfo testMethod) => [_values];

    // Keyed on the compiler, so the row runs again when the leg's driver pin moves.
    internal static string? SkipReason(bool windows, string? deviceName)
        => windows && deviceName?.StartsWith("llvmpipe (LLVM 21.1.4,", StringComparison.Ordinal) == true
            ? Reason
            : null;

    static string? DeviceName()
    {
        try
        {
            using GpuDeviceContext context = GpuDeviceContext.CreateHeadless();
            return context.Capabilities.DeviceName;
        }
        catch
        {
            // A broken device must fail the test, never skip it.
            return null;
        }
    }
}
