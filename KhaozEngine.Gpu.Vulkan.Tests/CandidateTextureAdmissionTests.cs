using System;
using System.Diagnostics;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData("texture-probe-cube-control")]
    [InlineData("texture-probe-cube-candidate")]
    [InlineData("texture-probe-usage-control")]
    [InlineData("texture-probe-usage-candidate")]
    [InlineData("texture-probe-mips-control")]
    [InlineData("texture-probe-mips-candidate")]
    [InlineData("texture-probe-mips-cube-control")]
    [InlineData("texture-probe-mips-cube-candidate")]
    [InlineData("texture-probe-msaa-copy-control")]
    [InlineData("texture-probe-msaa-copy-candidate")]
    [InlineData("texture-probe-matrix-control")]
    [InlineData("texture-probe-matrix-candidate")]
    [InlineData("texture-probe-transfer-control")]
    [InlineData("texture-probe-transfer-candidate")]
    public async Task TextureAdmissionRefusalsMatchControl(string scenario)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(typeof(CandidateTests).Assembly.Location);
        start.ArgumentList.Add(scenario);
        await VerifyLoaderProbe(start);
    }

    static int VerifyTextureAdmission(string scenario)
    {
        PointSilkAt(FixturePath("KHAOZ_NATIVE_VULKAN_LOADER"));
        using var fixture = new CandidateFixture();
        bool cube = scenario.StartsWith("texture-probe-cube-", StringComparison.Ordinal);
        bool mipExtent = scenario.StartsWith("texture-probe-mips-", StringComparison.Ordinal);
        bool managed = scenario.EndsWith("-control", StringComparison.Ordinal);
        if (managed)
            fixture.Invoke(CandidateFixture.Command.AllowNullDeviceLookups);
        bool matrix = scenario.StartsWith("texture-probe-matrix-", StringComparison.Ordinal);
        bool transfer = scenario.StartsWith("texture-probe-transfer-", StringComparison.Ordinal);
        if (transfer)
            fixture.Invoke(CandidateFixture.Command.AdvertiseFourSamples);
        else if (matrix)
        {
            fixture.Invoke(CandidateFixture.Command.DenySampledStorageCombination);
            fixture.Invoke(CandidateFixture.Command.DenyCubeArrays);
            fixture.Invoke(CandidateFixture.Command.AdvertiseFourSamples);
        }
        else if (!mipExtent && !scenario.StartsWith("texture-probe-msaa-copy-", StringComparison.Ordinal))
            fixture.Invoke(cube ? CandidateFixture.Command.DenyCubeArrays : CandidateFixture.Command.DenySampledStorageCombination);
        IGpuHeadlessDiagnosticProvider provider = managed ? new VulkanBackendProvider()
            : Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(KhaozEngineVulkan.CreateCandidate());
        var settings = provider.ResolveHeadlessSettings(new(false, false));
        using var device = provider.CreateHeadless(settings).Device;
        if (transfer)
        {
            VerifyTransferMatrix(device, fixture, managed ? TransferProvider.Control : TransferProvider.Candidate);
            return 0;
        }
        if (scenario.StartsWith("texture-probe-msaa-copy-", StringComparison.Ordinal))
        {
            VerifyMultisampledStagingCopies(device);
            return 0;
        }
        if (matrix)
        {
            fixture.Invoke(CandidateFixture.Command.PermitSampledStorageQueries);
            VerifyTextureMatrix(device, fixture, managed);
            return 0;
        }
        if (mipExtent)
        {
            if (scenario.StartsWith("texture-probe-mips-cube-", StringComparison.Ordinal))
                VerifyCubeShapeAdmission(device, fixture);
            else
                VerifyMipExtentAdmission(device, fixture);
            return 0;
        }
        using var sampled = device.Factory.CreateTexture(new(1, 1, MipFormat, GpuTextureUsage.Sampled));
        if (cube)
        {
            using var single = device.Factory.CreateTexture(new(1, 1, MipFormat,
                GpuTextureUsage.Sampled | GpuTextureUsage.Cubemap));
        }
        else
        {
            using var storage = device.Factory.CreateTexture(new(1, 1, MipFormat, GpuTextureUsage.Storage));
            fixture.Invoke(CandidateFixture.Command.PermitSampledStorageQueries);
        }

        var usage = GpuTextureUsage.Sampled | (cube ? GpuTextureUsage.Cubemap : GpuTextureUsage.Storage);
        var refusal = Assert.Throws<VulkanFeatureException>(() =>
            device.Factory.CreateTexture(new(1, 1, MipFormat, usage, arrayLayers: cube ? 2u : 1u)));
        Assert.Equal(VulkanFeatureRefusal.TextureFormatUsageUnsupported, refusal.Reason);
        Assert.Equal(MipFormat, refusal.Format);
        Assert.Equal(usage, refusal.Usage);
        AssertTextureParityValidated(device);
        return 0;
    }

    static void VerifyMipExtentAdmission(IGpuDevice device, CandidateFixture fixture)
    {
        const GpuTextureUsage usage = GpuTextureUsage.Sampled;
        using var control = device.Factory.CreateTexture(new(1, 1, MipFormat, usage));
        using var rectangular = device.Factory.CreateTexture(new(1, 8, MipFormat, usage, mipLevels: 4));
        fixture.Invoke(CandidateFixture.Command.FailNextImageCreation);
        var refusal = Assert.Throws<ArgumentException>(() =>
            device.Factory.CreateTexture(new(1, 1, MipFormat, usage, mipLevels: 2)));
        Assert.Equal("d", refusal.ParamName);
        Assert.Throws<VulkanResultException>(() => device.Factory.CreateTexture(new(1, 1, MipFormat, usage)));
        AssertTextureParityValidated(device);
    }

    static void VerifyCubeShapeAdmission(IGpuDevice device, CandidateFixture fixture)
    {
        const GpuTextureUsage usage = GpuTextureUsage.Sampled | GpuTextureUsage.Cubemap;
        var square = new GpuTextureDescription(2, 2, MipFormat, usage, mipLevels: 2);
        using var control = device.Factory.CreateTexture(square);
        fixture.Invoke(CandidateFixture.Command.FailNextImageCreation);
        AssertTextureFeatureRefusal(() =>
            device.Factory.CreateTexture(new(2, 1, MipFormat, usage, mipLevels: 3)), MipFormat, usage);
        Assert.Throws<VulkanResultException>(() => device.Factory.CreateTexture(square));
        AssertTextureParityValidated(device);
    }
}
