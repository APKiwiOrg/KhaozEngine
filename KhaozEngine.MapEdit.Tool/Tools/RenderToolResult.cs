using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Gpu.Internal;
using ModelContextProtocol.Protocol;

namespace KhaozEngine.MapEdit.Tools;

internal static class RenderToolResult
{
    internal static CallToolResult Capture(Func<IEnumerable<ContentBlock>> render) => ToolGuard.Guard(() =>
    {
        try
        {
            return new CallToolResult { Content = render().ToList() };
        }
        catch (Exception error)
        {
            GpuRefusalEvidence[] refusals = GpuRefusalEvidence.Capture(error);
            if (!refusals.Any(entry => entry.Reason is not null))
                throw;
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = error.Message }],
                StructuredContent = JsonSerializer.SerializeToElement(new { gpuRefusals = refusals }, GpuRefusalEvidence.Json),
            };
        }
    });
}
