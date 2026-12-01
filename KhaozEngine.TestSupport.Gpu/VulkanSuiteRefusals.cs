using System;
using System.Text.Json;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Tests.Gpu;

internal static class VulkanSuiteRefusals
{
    internal static string? Describe(Exception? exception)
        => exception is null ? null : JsonSerializer.Serialize(GpuRefusalEvidence.Capture(exception), GpuRefusalEvidence.Json);
}
