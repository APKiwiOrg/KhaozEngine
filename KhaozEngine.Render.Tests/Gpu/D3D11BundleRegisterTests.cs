using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>A bundled program's HLSL registers must be the ones the Direct3D 11 layout rule gives its positions.</summary>
public sealed class D3D11BundleRegisterTests
{
    static readonly GpuResourceLayoutElement TexElement = new("Tex", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment);
    static readonly GpuResourceLayoutElement SampElement = new("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment);

    static GpuResourceLayoutElement Uniform(string name) => new(name, GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex);

    static D3D11ResourceLayout[] Layouts(params GpuResourceLayoutElement[][] sets)
        => Array.ConvertAll(sets, set => new D3D11ResourceLayout(new GpuResourceLayoutDescription(set)));

    static GpuShaderProgram Program(params GpuShaderBinding[] bindings)
    {
        var stage = new GpuShaderStageCode("main", ReadOnlyMemory<byte>.Empty, "", "");
        return new GpuShaderProgram("hand-built", "", false, stage, stage, bindings);
    }

    static GpuShaderBinding Binding(string name, int set, int binding, GpuResourceKind kind, int register)
        => new(name, set, binding, kind, 0, register);

    static (GpuShaderProgram Program, D3D11ResourceLayout[] Layouts) Case(string shape) => shape switch
    {
        "sprite" => (GpuShaderBundle.FromAssembly(typeof(D3D11BundleRegisterTests).Assembly).Get("sprite"),
            Layouts([TexElement, SampElement], [Uniform("Vp")])),
        "later set" => (Program(
                Binding("Frame", 0, 0, GpuResourceKind.UniformBuffer, 0),
                Binding("Object", 1, 0, GpuResourceKind.UniformBuffer, 1),
                Binding("Tex", 1, 1, GpuResourceKind.TextureReadOnly, 0)),
            Layouts([Uniform("Frame")], [Uniform("Object"), TexElement])),
        "declaration order" => (Program(
                Binding("Tex", 0, 0, GpuResourceKind.TextureReadOnly, 1),
                Binding("Samp", 0, 1, GpuResourceKind.Sampler, 0),
                Binding("Vp", 1, 0, GpuResourceKind.UniformBuffer, 0)),
            Layouts([TexElement, SampElement], [Uniform("Vp")])),
        "set base" => (Program(
                Binding("Frame", 0, 0, GpuResourceKind.UniformBuffer, 0),
                Binding("Object", 1, 0, GpuResourceKind.UniformBuffer, 0),
                Binding("Tex", 1, 1, GpuResourceKind.TextureReadOnly, 0)),
            Layouts([Uniform("Frame")], [Uniform("Object"), TexElement])),
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    [Theory]
    [InlineData("sprite")]
    [InlineData("later set")]
    public void Registers_the_layout_rule_gives_are_accepted(string shape)
    {
        var (program, layouts) = Case(shape);
        D3D11RegisterScheme.RequireBundleRegisters(program, layouts);
    }

    [Theory]
    [InlineData("declaration order", 0, 0)]
    [InlineData("set base", 1, 0)]
    public void A_register_the_layout_rule_does_not_give_is_refused_naming_set_and_binding(string shape, int set, int binding)
    {
        var (program, layouts) = Case(shape);
        var refusal = Assert.Throws<ShaderValidationException>(() => D3D11RegisterScheme.RequireBundleRegisters(program, layouts));
        Assert.Equal(ShaderValidationRefusal.D3D11RegisterMismatch, refusal.Reason);
        Assert.Equal("hand-built", refusal.Label);
        Assert.Equal(set, refusal.Set);
        Assert.Equal(binding, refusal.Binding);
    }

    [Theory]
    [InlineData("matching", null, 0, 0)]
    [InlineData("wrong kind", ShaderValidationRefusal.BundleLayoutMismatch, 1, 1)]
    [InlineData("extra", ShaderValidationRefusal.BundleLayoutMismatch, 1, 2)]
    [InlineData("missing set", ShaderValidationRefusal.BundleLayoutMismatch, 1, 0)]
    [InlineData("swapped t/u indices", ShaderValidationRefusal.D3D11RegisterMismatch, 1, 0)]
    [InlineData("image register", ShaderValidationRefusal.D3D11RegisterMismatch, 1, 1)]
    public void Bundled_compute_checks_exact_layouts_and_the_shared_uav_sequence(
        string defect, ShaderValidationRefusal? reason, int set, int binding)
    {
        const GpuShaderStages stage = GpuShaderStages.Compute;
        var config = new GpuResourceLayoutElement("Config", GpuResourceKind.UniformBuffer, stage);
        var output = new GpuResourceLayoutElement("Output", GpuResourceKind.StructuredBufferReadWrite, stage);
        var input = new GpuResourceLayoutElement("Input", GpuResourceKind.TextureReadOnly, stage);
        var image = new GpuResourceLayoutElement("Image", GpuResourceKind.TextureReadWrite, stage);
        var sampler = new GpuResourceLayoutElement("Sampler", GpuResourceKind.Sampler, stage);
        var program = new GpuComputeProgram("mixed", "", new("computeMain", ReadOnlyMemory<byte>.Empty, "", ""),
            [
                Binding(config.Name, 0, 0, config.Kind, 0),
                Binding(output.Name, 0, 1, output.Kind, 0),
                Binding(sampler.Name, 0, 2, sampler.Kind, 0),
                Binding(input.Name, 1, 0, input.Kind, defect == "swapped t/u indices" ? 1 : 0),
                Binding(image.Name, 1, 1, image.Kind, defect is "swapped t/u indices" or "image register" ? 0 : 1),
            ], 8, 4, 2);
        D3D11ResourceLayout[] layouts = defect switch
        {
            "wrong kind" => Layouts([config, output, sampler], [input, output]),
            "extra" => Layouts([config, output, sampler], [input, image, config]),
            "missing set" => Layouts([config, output, sampler]),
            _ => Layouts([config, output, sampler], [input, image]),
        };
        var native = new D3D11ComputePipelineLifetimeTests.BundledComputeCompilerApi([1]);
        try
        {
            using IGpuComputeShader shader = native.CreateCompiler().CreateComputeShader(program);
            var description = new GpuComputePipelineDescription(shader, layouts);
            if (reason is null)
            {
                using var pipeline = new D3D11ComputePipeline(description);
            }
            else
            {
                var refusal = Assert.Throws<ShaderValidationException>(() => new D3D11ComputePipeline(description));
                Assert.Equal(reason, refusal.Reason);
                Assert.Equal("mixed", refusal.Label);
                Assert.Equal(set, refusal.Set);
                Assert.Equal(binding, refusal.Binding);
                Assert.Equal(stage, refusal.Stage);
            }
            Assert.Null(native.Handle);
        }
        finally
        {
            foreach (var layout in layouts) layout.Dispose();
        }
    }
}
