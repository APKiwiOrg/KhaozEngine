using System;
using System.Collections.Generic;
using System.Text.Json;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class VulkanComparisonFixtureRollbackTests
{
    [GpuTheory]
    [InlineData("visibility")]
    [InlineData("equivalence")]
    [InlineData("lock release")]
    public void ShaderRefusalClosesTheProbeDevice(string probe)
    {
        IGpuDevice? acquired = null;
        VulkanValidationPump? pump = null;
        var refusal = new VulkanFeatureException(VulkanFeatureRefusal.CandidateFeatureUnavailable, "Fixture refusal.");
        void Refuse(IGpuDevice device)
        {
            acquired = device;
            pump = (device as VulkanGpuDevice)?.EnabledValidationPump;
            throw refusal;
        }

        try
        {
            Assert.Same(refusal, Assert.Throws<VulkanFeatureException>(() =>
            {
                using IDisposable fixture = probe switch
                {
                    "visibility" => new TemporalVisibilityProbe(Refuse),
                    "equivalence" => new TemporalVisibilityEquivalenceProbe(8, 8, beforeShader: Refuse),
                    "lock release" => new TemporalLockReleaseProbe(8, Refuse),
                    _ => throw new ArgumentOutOfRangeException(nameof(probe)),
                };
            }));
            if (pump is not null) Assert.True(pump.TestClosed);
            AssertClosed(Assert.IsAssignableFrom<IGpuDevice>(acquired));
        }
        finally { acquired?.Dispose(); }
    }

    [GpuTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void MaterialRefusalDoesNotPublishTheSharedFixture(bool visibility)
    {
        var acquired = new List<IGpuDevice>();
        var refusal = new VulkanFeatureException(VulkanFeatureRefusal.CandidateFeatureUnavailable, "Fixture refusal.");
        void Refuse(IGpuDevice device) { acquired.Add(device); throw refusal; }

        try
        {
            using var lit = new LitVisibilityGpuScene(Refuse);
            using var lights = new ManyPointLightsScene(Refuse);
            void Use()
            {
                if (visibility) _ = lit.Scene;
                else _ = lights.Capture(ManyPointLightsScene.Surface.Model, 0, ManyPointLightsScene.LightQueue.None);
            }
            Assert.Same(refusal, Assert.Throws<VulkanFeatureException>(Use));
            Assert.Same(refusal, Assert.Throws<VulkanFeatureException>(Use));
            Assert.Equal(2, acquired.Count);
            Assert.NotSame(acquired[0], acquired[1]);
            Assert.All(acquired, AssertClosed);
        }
        finally { foreach (var device in acquired) device.Dispose(); }
    }

    [Fact]
    public void WaterCaptureRetainsTheWrappedFrameRefusal()
    {
        var cause = new VulkanFeatureException(VulkanFeatureRefusal.CandidateFeatureUnavailable, "Fixture refusal.")
        { FeatureName = "Present" };
        var capture = new TileWaterTopologyCapture { Name = "water", Error = cause };
        var wrapper = Assert.Throws<InvalidOperationException>(capture.ThrowIfFailed);
        GpuRefusalEvidence evidence = Assert.Single(JsonSerializer.Deserialize<GpuRefusalEvidence[]>(
            VulkanSuiteRefusals.Describe(wrapper)!, GpuRefusalEvidence.Json)!);
        Assert.Equal(nameof(VulkanFeatureRefusal.CandidateFeatureUnavailable), evidence.Reason);
        Assert.Equal("Present", evidence.Call);
        Assert.Equal("Present", evidence.Identifiers!["FeatureName"].GetString());
        Assert.Equal(new[] { typeof(InvalidOperationException).FullName! }, evidence.Wrappers);
    }

    static void AssertClosed(IGpuDevice device)
    {
        if (device is VulkanGpuDevice)
            Assert.Throws<ObjectDisposedException>(device.Present);
        else if (device.Backend == GpuBackendKind.VulkanNative)
            Assert.Throws<ObjectDisposedException>(() => device.Factory.CreateCommandList());
    }
}
