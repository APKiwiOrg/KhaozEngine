using System;
using System.Diagnostics;
using System.Threading.Tasks;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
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
    [InlineData("texture-probe-cube")]
    [InlineData("texture-probe-usage")]
    [InlineData("texture-probe-mips")]
    [InlineData("texture-probe-mips-cube")]
    [InlineData("texture-probe-msaa-copy")]
    [InlineData("texture-probe-matrix")]
    [InlineData("texture-probe-transfer")]
    public async Task TextureAdmissionRefusalsCarryTheirReason(string scenario)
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
        using var fixture = new CandidateFixture();
        bool cube = scenario == "texture-probe-cube";
        bool mipExtent = scenario.StartsWith("texture-probe-mips", StringComparison.Ordinal);
        bool matrix = scenario == "texture-probe-matrix";
        bool transfer = scenario == "texture-probe-transfer";
        if (matrix)
        {
            fixture.Invoke(CandidateFixture.Command.DenySampledStorageCombination);
            fixture.Invoke(CandidateFixture.Command.DenyCubeArrays);
            fixture.Invoke(CandidateFixture.Command.AdvertiseFourSamples);
        }
        else if (!transfer && !mipExtent && scenario != "texture-probe-msaa-copy")
            fixture.Invoke(cube ? CandidateFixture.Command.DenyCubeArrays : CandidateFixture.Command.DenySampledStorageCombination);
        IGpuHeadlessDiagnosticProvider provider = new CppVulkanProvider();
        var settings = provider.ResolveHeadlessSettings(new(false, false));
        if (transfer) fixture.Invoke(CandidateFixture.Command.AdvertiseFourSamples);
        using var device = provider.CreateHeadless(settings).Device;
        if (transfer)
        {
            VerifyTransferMatrix(device, fixture);
            return 0;
        }
        if (scenario == "texture-probe-msaa-copy")
        {
            VerifyMultisampledStagingCopies(device);
            return 0;
        }
        if (matrix)
        {
            fixture.Invoke(CandidateFixture.Command.PermitSampledStorageQueries);
            VerifyTextureMatrix(device, fixture);
            return 0;
        }
        if (mipExtent)
        {
            if (scenario == "texture-probe-mips-cube")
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
        AssertValidated(device);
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
        AssertValidated(device);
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
        AssertValidated(device);
    }
}
