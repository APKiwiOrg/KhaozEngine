using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

public sealed partial class RendererPerfConstructionTests
{
    [Theory]
    [InlineData("post.tonemap", "grade")]
    [InlineData("sprite", "")]
    public void The_graphics_capture_replays_the_exact_post_or_sprite_program(string id, string variant)
    {
        var program = id == "sprite" ? SpriteBatch.ShaderBundle.Value.Get(id, variant) : Render3DShaderBundle.Get(id, variant);
        var captured = CaptureGraphics(program);
        var inventory = RendererPerfCompilerJson.Parse(RendererPerfCompilerJson.Serialize(captured, 1048576), 1048576);
        var recipe = Assert.Single(inventory.Shaders);
        Assert.Equal(new RendererPerfBundleProgramReference(id, variant, GpuBackendKind.VulkanNative), recipe.BundleProgram);
        using var diagnostic = ComputeDiagnostic();
        var cold = CollectReplay(inventory, diagnostic, RendererPerfReplayPrograms.Source);

        Assert.Empty(cold.Failures);
        Assert.Equal(RendererPerfCollectionState.Complete, cold.Compiler.State);
        Assert.Equal(Assert.Single(inventory.Occurrences).Production.PipelineSha256, Assert.Single(cold.Pipelines).Identity.PipelineSha256);
    }

    [Fact]
    public void Cold_replay_refuses_a_substituted_graphics_stage_before_creating_a_shader()
    {
        var program = Render3DShaderBundle.Get("post.tonemap", "grade");
        var inventory = CaptureGraphics(program);
        var shader = Assert.Single(inventory.Shaders);
        var fragment = shader.Stages[1] with { Source = Convert.ToBase64String([1, 2, 3, 4]) };
        inventory = inventory with { Shaders = [shader with { Stages = shader.Stages.SetItem(1, fragment) }] };
        using var diagnostic = ComputeDiagnostic();
        diagnostic.FactoryFailure = new InvalidOperationException("Replay entered the factory before checking the recipe.");

        var cold = CollectReplay(inventory, diagnostic, RendererPerfReplayPrograms.Source);

        var error = Assert.IsType<RendererPerfReplayException>(Assert.Single(cold.Failures).Error);
        Assert.Equal((RendererPerfReplayRefusal.BundleGraphicsStageMismatch, "post.tonemap", "grade"),
            (error.Reason, error.ProgramId, error.Variant));
        Assert.Empty(cold.Pipelines);
    }

    static RendererPerfCompilerInventory CaptureGraphics(GpuShaderProgram program)
    {
        using var production = new RendererPerfConstructionFixture();
        var capture = new RendererPerfConstructionCapture(OneOperation());
        capture.BeginOperation(0);
        var factory = RendererPerfDevice.Wrap(production, Recorder(), capture).Factory;
        using var shader = factory.CreateShaders(program);
        var layouts = program.Bindings.GroupBy(binding => binding.Set)
            .Select(set => factory.CreateResourceLayout(new(set.Select(binding => new GpuResourceLayoutElement(
                binding.Name, binding.Kind, GpuShaderStages.Vertex | GpuShaderStages.Fragment)).ToArray()))).ToArray();
        try
        {
            using var pipeline = factory.CreateGraphicsPipeline(new()
            {
                ShaderSet = shader,
                ResourceLayouts = layouts,
                Topology = GpuPrimitiveTopology.TriangleList,
                VertexLayouts = [],
                BlendAttachments = [GpuBlendAttachment.OverrideBlend],
                Outputs = new(null, GpuPixelFormat.R8G8B8A8UNorm)
            });
        }
        finally
        {
            foreach (var layout in layouts) layout.Dispose();
        }
        capture.EndOperation();
        var inventory = capture.Freeze();
        Assert.True(inventory.Complete, inventory.Reason);
        return inventory;
    }
}
