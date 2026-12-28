using System;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal sealed partial record VulkanShaderIdentity
{
    internal static VulkanShaderIdentity Program(GpuShaderProgram program, ReadOnlySpan<byte> vertexArtifact)
        => GraphicsProgram(program, vertexArtifact, $"{BundleFrontend},program={program.Id},variant={program.Variant}"
            + (program.VertexPreciseMath ? ",precise=1" : ""));

    internal static VulkanShaderIdentity Program(GpuComputeProgram program, ReadOnlySpan<byte> artifact)
        => ComputeProgram(program, artifact, $"{BundleFrontend},program={program.Id},variant={program.Variant}");
}

internal sealed partial record VulkanPipelineIdentity
{
    internal static VulkanPipelineIdentity Compute(VulkanComputeShader shader, VulkanResourceLayout[] layouts)
        => Compute(shader.DiagnosticIdentity, Layout(layouts), (shader.ThreadGroupSizeX, shader.ThreadGroupSizeY, shader.ThreadGroupSizeZ));

    internal static VulkanPipelineIdentity Graphics(VulkanShaderSet shaders, VulkanResourceLayout[] layouts,
        VulkanGraphicsPipelineSpec spec)
        => Graphics(shaders.DiagnosticIdentity, Layout(layouts), spec, spec.Rasterizer.ScissorTestEnabled);

    static string Layout(VulkanResourceLayout[] layouts) => Layout(layouts, static layout => layout.Elements);
}
