using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    sealed class ForeignBinding : IGpuFramebuffer, IGpuResourceSet, IGpuPipeline, IGpuComputePipeline
    {
        public GpuOutputDescription Outputs => default;
        public uint Width => 4;
        public uint Height => 4;
        public void Dispose() { }
    }

    [NativeTheory]
    [InlineData("framebuffer", "framebuffer", "framebuffer", "a native Vulkan framebuffer bind")]
    [InlineData("vertex", "buffer", "buffer", "a native Vulkan vertex buffer bind")]
    [InlineData("index", "buffer", "buffer", "a native Vulkan index buffer bind")]
    [InlineData("set", "set", "resource set", "a native Vulkan bind")]
    [InlineData("graphics", "pipeline", "graphics pipeline", "a native Vulkan graphics pipeline bind")]
    [InlineData("compute", "pipeline", "compute pipeline", "a native Vulkan compute pipeline bind")]
    [InlineData("copy-source", "src", null, nameof(IGpuCommandList.CopyBuffer))]
    [InlineData("copy-destination", "dst", null, nameof(IGpuCommandList.CopyBuffer))]
    public void ARecordingRefusesAnotherProvidersBinding(string operation, string parameter, string? kind, string context)
    {
        using var device = Open();
        using var commands = device.Factory.CreateCommandList();
        using var foreign = new ForeignBinding();
        using var foreignBuffer = new ForeignBuffer();
        using var ownBuffer = Staging(device);

        (Action Apply, Type ActualType, Type ExpectedType) binding = operation switch
        {
            "framebuffer" => (() => commands.SetFramebuffer(foreign), typeof(ForeignBinding), typeof(CppGpuFramebuffer)),
            "vertex" => (() => commands.SetVertexBuffer(0, foreignBuffer), typeof(ForeignBuffer), typeof(CppGpuBuffer)),
            "index" => (() => commands.SetIndexBuffer(foreignBuffer, GpuIndexFormat.UInt16), typeof(ForeignBuffer), typeof(CppGpuBuffer)),
            "set" => (() => commands.SetGraphicsResourceSet(0, foreign), typeof(ForeignBinding), typeof(CppGpuResourceSet)),
            "graphics" => (() => commands.SetPipeline(foreign), typeof(ForeignBinding), typeof(CppGpuPipeline)),
            "compute" => (() => commands.SetComputePipeline(foreign), typeof(ForeignBinding), typeof(CppGpuComputePipeline)),
            "copy-source" => (() => commands.CopyBuffer(foreignBuffer, 0, ownBuffer, 0, 4), typeof(ForeignBuffer), typeof(CppGpuBuffer)),
            "copy-destination" => (() => commands.CopyBuffer(ownBuffer, 0, foreignBuffer, 0, 4), typeof(ForeignBuffer), typeof(CppGpuBuffer)),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };

        commands.Begin();
        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(binding.Apply);
        Assert.Equal((GpuResourceOwnershipRefusal.ForeignBackend, parameter, GpuBackendKind.VulkanNative),
            (refusal.Reason, refusal.ParamName, refusal.ExpectedBackend));
        Assert.Equal((binding.ActualType, binding.ExpectedType, kind, context),
            (refusal.ActualType, refusal.ExpectedType, refusal.ResourceKind, refusal.Context));
        commands.End();
    }
}
