using System;
using System.Collections.Immutable;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Render2D;
using Xunit;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

/// <summary>A compiled program's captured stages correspond to the stages each backend's identity code reports, and to no other.</summary>
public sealed class RendererPerfCompiledStageCorrespondenceTests
{
    static GpuShaderProgram Sprite() => SpriteBatch.ShaderBundle.Value.Get("sprite");

    static ImmutableArray<RendererPerfStageSource> Captured(GpuShaderProgram program, GpuBackendKind backend)
        => [.. RendererPerfCompiledStages.For(program, backend).Select(s => new RendererPerfStageSource(s.Stage, s.EntryPoint, s.Source, 0, 0, 0))];

    static ImmutableArray<GpuPipelineStageIdentity> Witnessed(GpuShaderProgram program, GpuBackendKind backend) => backend switch
    {
        GpuBackendKind.VulkanNative => VulkanShaderIdentity.Program(program, program.Vertex.Spirv.Span).Stages,
        GpuBackendKind.MetalNative => new MetalPipelineDiagnostics(
            [MetalShaderEvidence.Bundled(new(MetalShaderStage.Vertex, program.Vertex.EntryPoint, program.Vertex.Msl), program, null, default),
                MetalShaderEvidence.Bundled(new(MetalShaderStage.Fragment, program.Fragment.EntryPoint, program.Fragment.Msl), program, null, default)],
            "pipeline", "layout").ConstructionIdentity.Stages,
        GpuBackendKind.Direct3D11Native =>
            [D3D11Stage(program, program.Vertex, "vertex"), D3D11Stage(program, program.Fragment, "pixel")],
        _ => throw new ArgumentOutOfRangeException(nameof(backend)),
    };

    static GpuPipelineStageIdentity D3D11Stage(GpuShaderProgram program, GpuShaderStageCode code, string stage)
        => D3D11ShaderEvidence.Bundled(program, code, [1, 2, 3], stage, 0,
            new D3D11DiagnosticOptions(true, D3D11RecordMode.Deferred, false, false), new ReflectionApi()).StageIdentity!;

    [Theory]
    [InlineData(GpuBackendKind.VulkanNative)]
    [InlineData(GpuBackendKind.MetalNative)]
    [InlineData(GpuBackendKind.Direct3D11Native)]
    public void A_compiled_program_captured_for_a_backend_corresponds_to_that_backends_witness(GpuBackendKind backend)
    {
        GpuShaderProgram program = Sprite();

        Assert.Empty(RendererPerfCompilerCorrespondence.StageReasons(
            Captured(program, backend), Witnessed(program, backend), backend, RendererPerfPipelineKind.Graphics));
    }

    [Theory]
    [InlineData("foreign-encoding")]
    [InlineData("mixed-encoding")]
    [InlineData("changed-source")]
    public void A_compiled_program_whose_stages_disagree_with_the_witness_is_refused(string fault)
    {
        GpuShaderProgram program = Sprite();
        var backend = GpuBackendKind.MetalNative;
        var captured = Captured(program, backend);
        var witnessed = Witnessed(program, backend);
        switch (fault)
        {
            case "foreign-encoding":
                // Direct3D 11's own stages, presented as a Metal pipeline's.
                captured = Captured(program, GpuBackendKind.Direct3D11Native).Select(s => s with { Stage = s.Stage == "pixel" ? "fragment" : s.Stage }).ToImmutableArray();
                witnessed = [.. Witnessed(program, GpuBackendKind.Direct3D11Native).Select(s => s with { Stage = s.Stage == "pixel" ? "fragment" : s.Stage })];
                break;
            case "mixed-encoding":
                witnessed = witnessed.SetItem(0, witnessed[0] with
                {
                    SourceSha256 = GpuDiagnosticIdentityEncoding.Text(captured[0].Source, RendererPerfCompiledStages.Glsl),
                });
                break;
            case "changed-source":
                captured = captured.SetItem(1, captured[1] with { Source = captured[1].Source + "\n" });
                break;
        }

        Assert.NotEmpty(RendererPerfCompilerCorrespondence.StageReasons(captured, witnessed, backend, RendererPerfPipelineKind.Graphics));
    }

    [Theory]
    [InlineData(GpuBackendKind.VulkanNative)]
    [InlineData(GpuBackendKind.MetalNative)]
    [InlineData(GpuBackendKind.Direct3D11Native)]
    public void Compute_correspondence_accepts_one_stage_in_the_current_backends_bundle_encoding(GpuBackendKind backend)
    {
        var program = RendererPerfConstructionTests.ComputeBundle().GetCompute("step", "wide");
        var captured = CaptureCompute(program, backend);
        var witness = WitnessCompute(program, backend);

        Assert.Equal("compute", captured.Stage);
        Assert.Empty(ComputeReasons(captured, witness, backend));
        Assert.NotEmpty(ComputeReasons(captured with { EntryPoint = "changedEntry" }, witness, backend));
        Assert.NotEmpty(ComputeReasons(captured with
        {
            Source = backend == GpuBackendKind.VulkanNative ? Convert.ToBase64String([1, 2, 3, 4]) : captured.Source + "\n",
        }, witness, backend));
        Assert.NotEmpty(ComputeReasons(captured with { LocalX = captured.LocalX + 1 }, witness, backend));
        Assert.NotEmpty(ComputeReasons(captured with { LocalY = captured.LocalY + 1 }, witness, backend));
        Assert.NotEmpty(ComputeReasons(captured with { LocalZ = captured.LocalZ + 1 }, witness, backend));
        var foreignBackend = backend == GpuBackendKind.MetalNative ? GpuBackendKind.Direct3D11Native : GpuBackendKind.MetalNative;
        Assert.NotEmpty(ComputeReasons(CaptureCompute(program, foreignBackend), WitnessCompute(program, foreignBackend), backend));
    }

    static RendererPerfStageSource CaptureCompute(GpuComputeProgram program, GpuBackendKind backend)
    {
        var stage = Assert.Single(RendererPerfCompiledStages.For(program, backend));
        return new(stage.Stage, stage.EntryPoint, stage.Source, program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ);
    }

    static ImmutableArray<string> ComputeReasons(RendererPerfStageSource captured, GpuPipelineConstructionIdentity witness, GpuBackendKind backend)
        => RendererPerfCompilerCorrespondence.ShaderReasons([captured], witness, backend, RendererPerfPipelineKind.Compute, backend);

    static GpuPipelineConstructionIdentity WitnessCompute(GpuComputeProgram program, GpuBackendKind backend) => backend switch
    {
        GpuBackendKind.VulkanNative => WitnessVulkanCompute(program),
        GpuBackendKind.MetalNative => WitnessMetalCompute(program),
        GpuBackendKind.Direct3D11Native => WitnessD3D11Compute(program),
        _ => throw new ArgumentOutOfRangeException(nameof(backend)),
    };

    static GpuPipelineConstructionIdentity WitnessVulkanCompute(GpuComputeProgram program)
    {
        var modules = new VulkanShaderModuleCache(new InertShaderApi());
        using var shader = VulkanComputeShader.FromSpirv(modules, program);
        try
        {
            return VulkanPipelineDiagnostics.Production.Construction(VulkanPipelineIdentity.Compute(shader, []), 0);
        }
        finally { modules.DestroyAll(); }
    }

    static GpuPipelineConstructionIdentity WitnessMetalCompute(GpuComputeProgram program)
    {
        var stage = new MetalMslStage(MetalShaderStage.Compute, program.Compute.EntryPoint, program.Compute.Msl);
        var evidence = MetalShaderEvidence.Bundled(stage, program, null, fastMathEnabled: true);
        string layout = MetalPipelineIdentity.Layout([]);
        (uint x, uint y, uint z) = (program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ);
        return new MetalPipelineDiagnostics([evidence], MetalPipelineIdentity.Compute(evidence, layout, x, y, z), layout,
            x: x, y: y, z: z).ConstructionIdentity;
    }

    static GpuPipelineConstructionIdentity WitnessD3D11Compute(GpuComputeProgram program)
    {
        var evidence = D3D11ShaderEvidence.Bundled(program, [1, 2, 3], 0,
            new D3D11DiagnosticOptions(true, D3D11RecordMode.Deferred, false, false), new ReflectionApi());
        return D3D11PipelineIdentity.Compute(evidence, [], program.ThreadGroupSizeX,
            program.ThreadGroupSizeY, program.ThreadGroupSizeZ).ConstructionIdentity;
    }

    [Fact]
    public void The_bundled_D3D11_compute_pipeline_resolves_with_the_stored_entry_point()
    {
        var program = RendererPerfConstructionTests.ComputeBundle().GetCompute("step", "wide");
        var witness = WitnessD3D11Compute(program);
        var recipe = new RendererPerfPipelineRecipe(0, RendererPerfPipelineKind.Compute, 0, [], null, witness.CodeGenerationSha256, "");

        Assert.Equal(witness.PipelineSha256.Sha256, RendererPerfConstructionResolvedIdentity.Pipeline(
            recipe, witness, witness.LayoutSha256.Sha256!, GpuBackendKind.Direct3D11Native));
    }

    [Fact]
    public void The_bundled_D3D11_graphics_pipeline_resolves_with_both_stored_entry_points()
    {
        var program = Sprite();
        var diagnostics = new D3D11DiagnosticOptions(true, D3D11RecordMode.Deferred, false, false);
        var vertex = D3D11ShaderEvidence.Bundled(program, program.Vertex, [1, 2, 3], "vertex", 0, diagnostics, new ReflectionApi());
        var pixel = D3D11ShaderEvidence.Bundled(program, program.Fragment, [4, 5, 6], "pixel", 0, diagnostics, new ReflectionApi());
        var description = new GpuPipelineDescription
        {
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            Topology = GpuPrimitiveTopology.TriangleList,
            VertexLayouts = [],
            Outputs = new(null, GpuPixelFormat.R8G8B8A8UNorm)
        };
        var witness = D3D11PipelineIdentity.Graphics(vertex, pixel, [], description).ConstructionIdentity;
        var graphics = new RendererPerfGraphicsRecipe(default, [GpuBlendAttachment.OverrideBlend], default, default,
            GpuPrimitiveTopology.TriangleList, [], null, [GpuPixelFormat.R8G8B8A8UNorm], 1);
        var recipe = new RendererPerfPipelineRecipe(0, RendererPerfPipelineKind.Graphics, 0, [], graphics, witness.CodeGenerationSha256, "");

        Assert.Equal(witness.PipelineSha256.Sha256, RendererPerfConstructionResolvedIdentity.Pipeline(
            recipe, witness, witness.LayoutSha256.Sha256!, GpuBackendKind.Direct3D11Native));
    }

    sealed class ReflectionApi : ID3D11ShaderReflectionApi // gitleaks:allow The match is a shader reflection interface name.
    {
        public D3D11ShaderReflection Read(ReadOnlySpan<byte> dxbc, int maximumCreatorUtf8Bytes) => new("synthetic compiler observation", []);
    }

    sealed class InertShaderApi : IVulkanShaderApi
    {
        public ulong CreateShaderModule(ReadOnlySpan<byte> spirv) => 1;
        public void DestroyShaderModule(ulong module) { }
    }
}
