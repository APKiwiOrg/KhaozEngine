using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

internal static class RendererPerfReplayGraph
{
    internal static object Create(RendererPerfCompilerInventory inventory, RendererPerfPipelineRecipe recipe,
        IGpuResourceFactory factory, GpuBackendKind backend, IGpuShaderProgramSource? programSource,
        List<(string Kind, IDisposable Resource)> owned, RendererPerfUnitBudget budget)
    {
        T Create<T>(string kind, Func<T> create) where T : IDisposable
        {
            budget.Check("renderer.graph." + kind + ".before");
            T resource = create(); owned.Add((kind, resource));
            budget.Check("renderer.graph." + kind + ".after");
            return resource;
        }
        var shaderRecipe = inventory.Shaders[recipe.ShaderId];
        var stages = shaderRecipe.Stages;
        var program = shaderRecipe.BundleProgram is { } reference
            ? ResolveCompute(shaderRecipe, reference, recipe.Kind, backend, programSource) : null;
        IDisposable shader = recipe.Kind == RendererPerfPipelineKind.Compute
            ? Create("shader", () => program is null
                ? factory.CreateComputeShaderFromSpirv(stages[0].Source) : factory.CreateComputeShader(program))
            : Create("shader", () => factory.CreateShadersFromSpirv(stages[0].Source, stages[1].Source));
        var layouts = recipe.LayoutIds.Select(id => Create("layout", () => factory.CreateResourceLayout(
            new GpuResourceLayoutDescription(inventory.Layouts[id].Elements.ToArray())))).ToArray();
        if (recipe.Kind == RendererPerfPipelineKind.Compute)
            return Create("pipeline", () => factory.CreateComputePipeline(new((IGpuComputeShader)shader, layouts)));
        var g = recipe.Graphics ?? throw new InvalidOperationException("Graphics recipe omitted state.");
        return Create("pipeline", () => factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            ShaderSet = (IGpuShaderSet)shader,
            ResourceLayouts = layouts,
            BlendFactor = g.BlendFactor,
            BlendAttachments = g.BlendAttachments.ToArray(),
            DepthStencil = g.DepthStencil,
            Rasterizer = g.Rasterizer,
            Topology = g.Topology,
            VertexLayouts = g.VertexLayouts.Select(v => new GpuVertexLayoutDescription(v.Stride, v.InstanceStepRate, v.Elements.ToArray())).ToList(),
            Outputs = new GpuOutputDescription(g.Depth, g.Colour.ToArray()).WithSampleCount(g.SampleCount)
        }));
    }

    static GpuComputeProgram ResolveCompute(RendererPerfShaderRecipe shader, RendererPerfBundleProgramReference reference,
        RendererPerfPipelineKind kind, GpuBackendKind backend, IGpuShaderProgramSource? source)
    {
        RendererPerfReplayException Refuse(RendererPerfReplayRefusal reason, string message) => new(reason, reference, backend, message);
        if (kind != RendererPerfPipelineKind.Compute)
            throw Refuse(RendererPerfReplayRefusal.BundleProgramKindMismatch, "A bundled compute reference requires a compute pipeline.");
        if (reference.Backend != backend || RendererPerfCompiledStages.BundleEncoding(backend) is null)
            throw Refuse(RendererPerfReplayRefusal.BundleBackendMismatch, "The bundled compute capture targets a different or unsupported backend.");
        if (source is null)
            throw Refuse(RendererPerfReplayRefusal.BundleProgramSourceMissing, "Bundled compute replay requires a program source.");
        var program = source.GetCompute(reference.Id, reference.Variant);
        if (program is null || program.Id != reference.Id || program.Variant != reference.Variant)
            throw Refuse(RendererPerfReplayRefusal.BundleProgramIdentityMismatch, "The source returned a different bundled compute program.");
        if (shader.Stages.Length != 1 || !RendererPerfCompiledStages.MatchesCompute(shader.Stages[0], program.Compute, backend))
            throw Refuse(RendererPerfReplayRefusal.BundleComputeStageMismatch, "The captured compute stage disagrees with the bundle entry or payload.");
        var stage = shader.Stages[0];
        if ((stage.LocalX, stage.LocalY, stage.LocalZ) != (program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ))
            throw Refuse(RendererPerfReplayRefusal.BundleComputeWorkgroupMismatch, "The captured compute workgroup dimensions disagree with the bundle.");
        return program;
    }
}
