using System;
using KhaozEngine.Gpu;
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
