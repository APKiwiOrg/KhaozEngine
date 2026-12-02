using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.MapEdit;
using KhaozEngine.Tests.Gpu;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using Xunit;

namespace KhaozEngine.Tests.MapEditTool;

public sealed partial class NativeMapCaptureWireTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RenderToolReturnsTheWrappedGpuRefusal(bool eligibleDeviceMissing)
    {
        string dir = Temp();
        try
        {
            var fixture = FocusFixture(dir);
            await using var harness = await McpWire.StartAsync(fixture.Policy);
            Assert.False((await harness.Client.CallAsync("map_open",
                new Dictionary<string, object?> { ["path"] = fixture.World })).IsError == true);
            string[] names = ["first adapter", "second adapter"];
            string?[] rejections = ["missing queue", null];
            Exception failure = eligibleDeviceMissing
                ? new VulkanBackendCreationStateException(VulkanBackendCreationRefusal.EligibleDeviceMissing, "Fixture refusal.")
                { CandidateCount = names.Length, CandidateNames = names, CandidateRejections = rejections }
                : new VulkanFeatureException(VulkanFeatureRefusal.CandidateFeatureUnavailable, "Fixture refusal.")
                { FeatureName = "CreateTexture", AttachmentIndex = 2 };
            harness.Services.GetRequiredService<RenderService>().NativeCapture = _ =>
            {
                MapRenderCapture.CaptureFailureForTests(failure);
                throw new InvalidOperationException();
            };

            CallToolResult result = await harness.Client.CallAsync("render_view", Arguments(FocusRequest(5)));
            Assert.True(result.IsError == true);
            JsonElement data = Assert.IsType<JsonElement>(result.StructuredContent);
            GpuRefusalEvidence entry = Assert.Single(data.GetProperty("gpuRefusals")
                .Deserialize<GpuRefusalEvidence[]>(GpuRefusalEvidence.Json)!);
            if (eligibleDeviceMissing)
            {
                Assert.Equal(nameof(VulkanBackendCreationRefusal.EligibleDeviceMissing), entry.Reason);
                Assert.Equal(names, entry.Identifiers!["CandidateNames"].Deserialize<string[]>());
                Assert.Equal(rejections, entry.Identifiers!["CandidateRejections"].Deserialize<string?[]>());
            }
            else
            {
                Assert.Equal(nameof(VulkanFeatureRefusal.CandidateFeatureUnavailable), entry.Reason);
                Assert.Equal("CreateTexture", entry.Call);
                Assert.Equal("2", entry.Identifiers!["AttachmentIndex"].GetString());
            }
            Assert.Equal(new[] { typeof(MapRenderException).FullName! }, entry.Wrappers);
            var received = Assert.Throws<WireRenderRefused>(() => RequireRenderSuccess(result));
            GpuRefusalEvidence reported = Assert.Single(JsonSerializer.Deserialize<GpuRefusalEvidence[]>(
                VulkanSuiteRefusals.Describe(received)!, GpuRefusalEvidence.Json)!);
            Assert.Equal(entry.Reason, reported.Reason);
            Assert.Equal(entry.Call, reported.Call);
            Assert.All(entry.Identifiers!, identifier =>
                Assert.True(JsonElement.DeepEquals(identifier.Value, reported.Identifiers![identifier.Key])));
            Assert.Equal(new[] { typeof(WireRenderRefused).FullName!, typeof(MapRenderException).FullName! }, reported.Wrappers);
        }
        finally { Directory.Delete(dir, true); }
    }

    static void RequireRenderSuccess(CallToolResult result)
    {
        if (result.IsError != true) return;
        if (result.StructuredContent is JsonElement { ValueKind: JsonValueKind.Object } content
            && content.TryGetProperty("gpuRefusals", out var refusals)
            && refusals.Deserialize<GpuRefusalEvidence[]>(GpuRefusalEvidence.Json) is { Length: > 0 } evidence)
            throw new WireRenderRefused(evidence);
        Assert.False(result.IsError == true, WireText(result));
    }

    sealed class WireRenderRefused(IReadOnlyList<GpuRefusalEvidence> refusals)
        : InvalidOperationException("The render tool reported a GPU refusal."), IGpuRefusalEvidenceSource
    {
        public IReadOnlyList<GpuRefusalEvidence> Refusals { get; } = refusals;
    }
}
