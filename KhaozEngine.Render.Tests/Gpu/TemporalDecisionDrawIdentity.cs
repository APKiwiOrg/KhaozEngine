using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal sealed record TemporalDecisionDrawIdentity(GpuShaderProgram? Program, GpuShaderRequestStage Vertex,
    GpuShaderRequestStage Fragment)
{
    internal static TemporalDecisionDrawIdentity Legacy(GpuBackendKind backend, string vertex, string fragment)
    {
        string entry = backend == GpuBackendKind.MetalNative ? "main0" : "main";
        return new(null, new(GpuShaderStages.Vertex, entry, GpuDiagnosticIdentityEncoding.Text(vertex, "glsl.utf8/1")),
            new(GpuShaderStages.Fragment, entry, GpuDiagnosticIdentityEncoding.Text(fragment, "glsl.utf8/1")));
    }

    internal static TemporalDecisionDrawIdentity Bundled(GpuBackendKind backend, GpuShaderProgram program) =>
        new(program, GpuShaderRequestObservation.BundleStage(backend, GpuShaderStages.Vertex, program.Vertex),
            GpuShaderRequestObservation.BundleStage(backend, GpuShaderStages.Fragment, program.Fragment));

    internal void Require(GpuBackendKind backend, IGpuShaderSet shaders, IGpuPipeline submitted)
    {
        GpuShaderProgram? actual = shaders switch
        {
            MetalShaderSet metal => metal.Program,
            VulkanShaderSet vulkan => vulkan.Program,
            D3D11ShaderSet d3d11 => d3d11.Program,
            _ => throw new NotSupportedException($"No temporal shader identity for {shaders.GetType().Name}."),
        };
        Assert.Equal((Program?.Id, Program?.Variant), (actual?.Id, actual?.Variant));
        RequireStages(backend, submitted);
    }

    internal void RequireStages(GpuBackendKind backend, IGpuPipeline submitted)
    {
        var diagnostics = Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(submitted);
        string fragment = backend == GpuBackendKind.Direct3D11Native ? "pixel" : "fragment";
        Assert.Collection(diagnostics.ConstructionIdentity.Stages,
            stage => RequireStage("vertex", Vertex, stage), stage => RequireStage(fragment, Fragment, stage));
    }

    static void RequireStage(string stage, GpuShaderRequestStage expected, GpuPipelineStageIdentity actual)
    {
        Assert.Equal((stage, expected.EntryPoint, expected.Payload), (actual.Stage, actual.EntryPoint, actual.SourceSha256));
    }
}
