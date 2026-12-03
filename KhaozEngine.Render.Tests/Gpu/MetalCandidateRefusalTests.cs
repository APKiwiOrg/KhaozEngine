using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.TestKit;
using Xunit;
using static KhaozEngine.Gpu.Metal.MetalCandidateOperationRefusal;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class MetalCandidateRefusalTests
{
    [MetalCandidateTheory]
    [InlineData(nameof(IGpuResourceFactory.CreateCommandList), RecordingNotImplemented)]
    [InlineData(nameof(IGpuDevice.WaitForIdle), RecordingNotImplemented)]
    [InlineData(nameof(IGpuResourceFactory.CreateBuffer), BufferTransferNotImplemented)]
    [InlineData(nameof(IGpuDevice.Unmap), TextureTransferNotImplemented)]
    [InlineData(nameof(IGpuResourceFactory.CreateTexture), GraphicsResourcesNotImplemented)]
    [InlineData(nameof(IGpuResourceFactory.CreateShadersFromSpirv), GraphicsShaderNotImplemented)]
    [InlineData(nameof(IGpuResourceFactory.CreateComputeShaderFromSpirv), ComputeNotImplemented)]
    [InlineData(nameof(IGpuDevice.ResizeSwapchain), PresentationNotImplemented)]
    public void UnimplementedOperationReportsItsFamilyAndCommand(string command, MetalCandidateOperationRefusal reason)
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        Action operation = command switch
        {
            nameof(IGpuDevice.WaitForIdle) => device.WaitForIdle,
            nameof(IGpuResourceFactory.CreateCommandList) => () => device.Factory.CreateCommandList(),
            nameof(IGpuResourceFactory.CreateBuffer) => () => device.Factory.CreateBuffer(new(16, GpuBufferUsage.VertexBuffer)),
            nameof(IGpuDevice.Unmap) => () => device.Unmap((IGpuTexture)null!),
            nameof(IGpuResourceFactory.CreateTexture) => () => device.Factory.CreateTexture(default),
            nameof(IGpuResourceFactory.CreateShadersFromSpirv) => () => device.Factory.CreateShadersFromSpirv("", ""),
            nameof(IGpuResourceFactory.CreateComputeShaderFromSpirv) => () => device.Factory.CreateComputeShaderFromSpirv(""),
            nameof(IGpuDevice.ResizeSwapchain) => () => device.ResizeSwapchain(8, 8),
            _ => throw new ArgumentOutOfRangeException(nameof(command)),
        };
        var refusal = Assert.Throws<MetalCandidateOperationUnsupportedException>(operation);
        Assert.Equal((reason, command, GpuBackendKind.MetalNative), (refusal.Reason, refusal.Command, refusal.Backend));
    }

    [MetalCandidateFact]
    public void TimestampRefusalUsesTheSharedContract()
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        var failure = Assert.Throws<GpuTimestampUnsupportedException>(() => device.Factory.CreateTimestampPool(2));
        Assert.Equal(GpuTimestampRefusal.TimestampUnsupported, failure.Reason);
        Assert.Equal(GpuBackendKind.MetalNative, failure.Backend);
        Assert.Equal(nameof(IGpuResourceFactory.CreateTimestampPool), failure.Command);
    }

    [MetalCandidateFact]
    public void DisposedDeviceRevokesFactoryAdmission()
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        IGpuResourceFactory factory = device.Factory;
        device.Dispose();
        Assert.Throws<ObjectDisposedException>(() => factory.CreateFence());
    }

    [MetalCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void LiveCompiledFactoryRefusesWithProgramAndOperationIdentity(bool compute)
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        var refusal = Assert.Throws<GpuCompiledShaderUnsupportedException>(CompiledRequest(device.Factory, compute));
        Assert.Equal(GpuCompiledShaderRefusal.CompiledProgramsUnavailable, refusal.Reason);
        Assert.Equal(compute ? "ocean.row" : "post.blit", refusal.ProgramId);
        Assert.Equal(compute ? "n32" : "", refusal.Variant);
        Assert.Equal(device.Factory.GetType(), refusal.FactoryType);
        Assert.Equal(compute ? nameof(IGpuResourceFactory.CreateComputeShader) : nameof(IGpuResourceFactory.CreateShaders), refusal.Command);
        Assert.Equal(GpuBackendKind.MetalNative, refusal.Backend);
    }

    [MetalCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisposedCompiledFactoryRevokesAdmission(bool compute)
    {
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        Action create = CompiledRequest(device.Factory, compute);
        device.Dispose();
        Assert.Throws<ObjectDisposedException>(create);
    }

    static Action CompiledRequest(IGpuResourceFactory factory, bool compute)
    {
        if (compute)
        {
            var program = Render3DShaderBundle.GetCompute("ocean.row", "n32");
            return () => factory.CreateComputeShader(program);
        }

        var graphics = Render3DShaderBundle.Get("post.blit");
        return () => factory.CreateShaders(graphics);
    }

    [MetalCandidateFact]
    public void CandidateCannotCreateACocoaDevice()
    {
        IGpuBackendProvider provider = GpuBackendProviders.Require(GpuBackendKind.MetalNative);
        var failure = Assert.Throws<MetalBackendCreationUnsupportedException>(() =>
            provider.CreateForWindow(new(new(GpuWindowKind.Cocoa, IntPtr.Zero), 8, 8, false)));
        Assert.Equal(MetalBackendCreationRefusal.CandidateHeadlessOnly, failure.Reason);
        Assert.Equal(GpuWindowKind.Cocoa, failure.WindowKind);
        Assert.Equal(GpuBackendKind.MetalNative, failure.Backend);
    }

    [MetalCandidateFact]
    public void DiagnosticSettingsRefuseWithTheirOwnReason()
    {
        var provider = Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(
            GpuBackendProviders.Require(GpuBackendKind.MetalNative));
        var failure = Assert.Throws<MetalCandidateOperationUnsupportedException>(
            () => provider.ResolveHeadlessSettings(new(true, false)));
        Assert.Equal(DiagnosticsNotImplemented, failure.Reason);
        Assert.Equal(nameof(IGpuHeadlessDiagnosticProvider.ResolveHeadlessSettings), failure.Command);
    }

    [MetalCandidateFact]
    public void ForeignDiagnosticSettingsUseTheBackendArgumentContract()
    {
        var provider = Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(
            GpuBackendProviders.Require(GpuBackendKind.MetalNative));
        var failure = Assert.Throws<GpuBackendCreationArgumentException>(() => provider.CreateHeadless(null!));
        Assert.Equal(GpuBackendCreationRefusal.ForeignDiagnosticSettings, failure.Reason);
        Assert.Equal("settings", failure.ParamName);
        Assert.Equal(GpuBackendKind.MetalNative, failure.ExpectedBackend);
    }

    internal static string? SkipReason() =>
        MetalTestProvider.IsCandidate && Environment.GetEnvironmentVariable("KE_GRAPHICS_BACKEND") == "metal-native"
            ? GpuTestGate.SkipReason()
            : "Requires the explicitly selected Metal candidate.";
}

sealed class MetalCandidateFactAttribute : FactAttribute
{
    public MetalCandidateFactAttribute() => Skip = MetalCandidateRefusalTests.SkipReason();
}

sealed class MetalCandidateTheoryAttribute : TheoryAttribute
{
    public MetalCandidateTheoryAttribute() => Skip = MetalCandidateRefusalTests.SkipReason();
}
