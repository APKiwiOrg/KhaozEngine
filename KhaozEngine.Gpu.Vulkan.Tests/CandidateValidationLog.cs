using System.Collections.Generic;
using System.Runtime.CompilerServices;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu.Vulkan.Internal;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

/// <summary>Routes warning and error log lines to the console and a recent-line ring when Vulkan validation is armed.</summary>
internal static class CandidateValidationLog
{
    static RecentLogSink? s_recent;

    /// <summary>The most recent warning and error lines, oldest first, or none when validation is unarmed.</summary>
    internal static IReadOnlyList<string> RecentLines => s_recent?.Snapshot() ?? [];

    [ModuleInitializer]
    internal static void Initialize()
    {
        if (VulkanValidation.FromEnvironment(out _) == VulkanValidationMode.Off) return;

        // The validation pump logs through the Log facade, which discards every line until it is configured.
        s_recent = new RecentLogSink(capacity: 64);
        var options = new LoggerOptions { Synchronous = true, MinimumLevel = LogLevel.Warn };
        options.Sinks.Add(new ConsoleSink(useStdErrForErrors: false));
        options.Sinks.Add(s_recent);
        Log.Configure(options);
    }
}
