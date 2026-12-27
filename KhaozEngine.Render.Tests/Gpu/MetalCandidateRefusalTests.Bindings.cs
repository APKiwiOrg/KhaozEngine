using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class MetalCandidateRefusalTests
{
    sealed class ForeignComputePipeline : IGpuComputePipeline
    {
        public void Dispose() { }
    }

    [MetalCandidateTheory]
    [InlineData("framebuffer", "fb", "framebuffer", nameof(IGpuCommandList.SetFramebuffer))]
    [InlineData("vertex", "b", "buffer", nameof(IGpuCommandList.SetVertexBuffer))]
    [InlineData("index", "b", "buffer", nameof(IGpuCommandList.SetIndexBuffer))]
    [InlineData("set", "set", "resource set", nameof(IGpuCommandList.SetGraphicsResourceSet))]
    [InlineData("graphics", "pipeline", "graphics pipeline", nameof(IGpuCommandList.SetPipeline))]
    [InlineData("compute", "p", "compute pipeline", nameof(IGpuCommandList.SetComputePipeline))]
    [InlineData("copy-source", "src", "buffer", nameof(IGpuCommandList.CopyBuffer))]
    [InlineData("copy-destination", "dst", "buffer", nameof(IGpuCommandList.CopyBuffer))]
    public void ARecordingRefusesAnotherProvidersBinding(string operation, string parameter, string kind, string context)
    {
        using var device = MetalTestProvider.CreateHeadless();
        using var commands = device.Factory.CreateCommandList();
        using var foreignFramebuffer = new FakeFramebuffer(default, 4, 4);
        using var foreignSet = new FakeResourceSet();
        using var foreignPipeline = new FakePipeline();
        using var foreignComputePipeline = new ForeignComputePipeline();
        using var foreignBuffer = new FakeBuffer(16);
        using var ownBuffer = device.Factory.CreateBuffer(new(16, GpuBufferUsage.Staging));

        (Action Apply, Type ActualType, Type ExpectedType) binding = operation switch
        {
            "framebuffer" => (() => commands.SetFramebuffer(foreignFramebuffer), typeof(FakeFramebuffer), typeof(CppMetalFramebuffer)),
            "vertex" => (() => commands.SetVertexBuffer(0, foreignBuffer), typeof(FakeBuffer), typeof(CppMetalBuffer)),
            "index" => (() => commands.SetIndexBuffer(foreignBuffer, GpuIndexFormat.UInt16), typeof(FakeBuffer), typeof(CppMetalBuffer)),
            "set" => (() => commands.SetGraphicsResourceSet(0, foreignSet), typeof(FakeResourceSet), typeof(CppMetalSet)),
            "graphics" => (() => commands.SetPipeline(foreignPipeline), typeof(FakePipeline), typeof(CppMetalPipeline)),
            "compute" => (() => commands.SetComputePipeline(foreignComputePipeline), typeof(ForeignComputePipeline), typeof(CppMetalComputePipeline)),
            "copy-source" => (() => commands.CopyBuffer(foreignBuffer, 0, ownBuffer, 0, 4), typeof(FakeBuffer), typeof(CppMetalBuffer)),
            "copy-destination" => (() => commands.CopyBuffer(ownBuffer, 0, foreignBuffer, 0, 4), typeof(FakeBuffer), typeof(CppMetalBuffer)),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };

        commands.Begin();
        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(binding.Apply);
        Assert.Equal((GpuResourceOwnershipRefusal.ForeignBackend, parameter, GpuBackendKind.MetalNative),
            (refusal.Reason, refusal.ParamName, refusal.ExpectedBackend));
        Assert.Equal((binding.ActualType, binding.ExpectedType, kind, context),
            (refusal.ActualType, refusal.ExpectedType, refusal.ResourceKind, refusal.Context));
        commands.End();
    }
}
