using System;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    public sealed class GpuShaderBindingCheckTests
    {
        static readonly GpuResourceLayoutDescription SpriteTextureLayout = new(
            new GpuResourceLayoutElement("Tex", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment));

        static readonly GpuResourceLayoutDescription SpriteViewLayout = new(
            new GpuResourceLayoutElement("Vp", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex, dynamic: true));

        static GpuShaderProgram Sprite(params GpuShaderBinding[] bindings)
        {
            var stage = new GpuShaderStageCode("main", ReadOnlyMemory<byte>.Empty, "", "");
            return new GpuShaderProgram("sprite", "", false, stage, stage, bindings);
        }

        static readonly GpuShaderBinding Tex = new("Tex", 0, 0, GpuResourceKind.TextureReadOnly, 0, 0);
        static readonly GpuShaderBinding Samp = new("Samp", 0, 1, GpuResourceKind.Sampler, 0, 0);
        static readonly GpuShaderBinding Vp = new("Vp", 1, 0, GpuResourceKind.UniformBuffer, 0, 0);

        static readonly GpuResourceLayoutDescription Empty = new();

        [Theory]
        [InlineData("sprite")]
        [InlineData("trailing empty layout")]
        [InlineData("unread empty set")]
        public void Accepts_bindings_that_match_the_declared_layouts_one_to_one(string shape)
        {
            var (program, layouts) = shape switch
            {
                "sprite" => (Sprite(Tex, Samp, Vp), new[] { SpriteTextureLayout, SpriteViewLayout }),
                "trailing empty layout" => (Sprite(Tex, Samp, Vp), new[] { SpriteTextureLayout, SpriteViewLayout, Empty }),
                _ => (Sprite(Vp), new[] { Empty, SpriteViewLayout }),
            };
            GpuShaderBindingCheck.RequireMatches(program, layouts);
        }

        [Theory]
        [InlineData("trailing element", 0, 2)]
        [InlineData("unread set", 1, 0)]
        [InlineData("repeated binding", 0, 1)]
        [InlineData("mismatch before a later repeat", 0, 0)]
        public void Refuses_a_declared_element_without_exactly_one_binding(string shape, int set, int binding)
        {
            var extra = new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("Tex", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
                new GpuResourceLayoutElement("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment),
                new GpuResourceLayoutElement("Extra", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment));
            var (program, layouts) = shape switch
            {
                "trailing element" => (Sprite(Tex, Samp, Vp), new[] { extra, SpriteViewLayout }),
                "unread set" => (Sprite(Tex, Samp), new[] { SpriteTextureLayout, SpriteViewLayout }),
                "mismatch before a later repeat" => (Sprite(Tex with { Kind = GpuResourceKind.Sampler }, Samp, Vp, Vp with { Name = "Again" }),
                    new[] { SpriteTextureLayout, SpriteViewLayout }),
                _ => (Sprite(Tex, Samp, Samp with { Name = "Again" }, Vp), new[] { SpriteTextureLayout, SpriteViewLayout }),
            };
            var ex = Assert.Throws<ShaderValidationException>(() => GpuShaderBindingCheck.RequireMatches(program, layouts));
            Assert.Equal(ShaderValidationRefusal.BundleLayoutMismatch, ex.Reason);
            Assert.Equal("sprite", ex.Label);
            Assert.Equal(set, ex.Set);
            Assert.Equal(binding, ex.Binding);
        }

        [Fact]
        public void Refuses_a_kind_mismatch_naming_set_and_binding()
        {
            var wrongKind = Samp with { Kind = GpuResourceKind.TextureReadOnly };
            var ex = Assert.Throws<ShaderValidationException>(() => GpuShaderBindingCheck.RequireMatches(
                Sprite(Tex, wrongKind, Vp), [SpriteTextureLayout, SpriteViewLayout]));
            Assert.Equal(ShaderValidationRefusal.BundleLayoutMismatch, ex.Reason);
            Assert.Equal("sprite", ex.Label);
            Assert.Equal(0, ex.Set);
            Assert.Equal(1, ex.Binding);
        }

        [Theory]
        [InlineData(0, 2)]
        [InlineData(2, 0)]
        [InlineData(int.MaxValue, 0)]
        public void Refuses_a_binding_past_the_declared_layout(int set, int binding)
        {
            var past = new GpuShaderBinding("Extra", set, binding, GpuResourceKind.UniformBuffer, 0, 0);
            var ex = Assert.Throws<ShaderValidationException>(() => GpuShaderBindingCheck.RequireMatches(
                Sprite(Tex, Samp, Vp, past), [SpriteTextureLayout, SpriteViewLayout]));
            Assert.Equal(ShaderValidationRefusal.BundleLayoutMismatch, ex.Reason);
            Assert.Equal(set, ex.Set);
            Assert.Equal(binding, ex.Binding);
        }

        [Theory]
        [InlineData(null, 0, 0)]
        [InlineData("missing set", 1, 0)]
        [InlineData("extra slot", 0, 1)]
        [InlineData("wrong kind", 1, 0)]
        public void The_compute_layout_reports_the_first_missing_extra_or_wrong_kind_slot(string? defect, int set, int binding)
        {
            var compute = new GpuComputeProgram("step", "", new GpuShaderStageCode("computeMain", ReadOnlyMemory<byte>.Empty, "", ""),
                [
                    new("Config", 0, 0, GpuResourceKind.UniformBuffer, 0, 0),
                    new("Input", 1, 0, GpuResourceKind.StructuredBufferReadOnly, 1, 0),
                    new("Output", 1, 1, GpuResourceKind.StructuredBufferReadWrite, 2, 0),
                ], 8, 4, 2);
            GpuResourceLayoutElement config = new("Config", GpuResourceKind.UniformBuffer, GpuShaderStages.Compute);
            GpuResourceLayoutElement input = new("Input", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Compute);
            GpuResourceLayoutElement output = new("Output", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute);
            var configLayout = new GpuResourceLayoutDescription(config);
            var storageLayout = new GpuResourceLayoutDescription(input, output);
            GpuResourceLayoutDescription[] layouts = defect switch
            {
                "missing set" => [configLayout],
                "extra slot" => [new(config, new("Extra", GpuResourceKind.Sampler, GpuShaderStages.Compute)), storageLayout],
                "wrong kind" => [configLayout, new(new("Input", GpuResourceKind.TextureReadOnly, GpuShaderStages.Compute), output)],
                _ => [configLayout, storageLayout],
            };

            if (defect is null)
            {
                GpuShaderBindingCheck.RequireMatches(compute, layouts);
                return;
            }

            var ex = Assert.Throws<ShaderValidationException>(() => GpuShaderBindingCheck.RequireMatches(compute, layouts));
            Assert.Equal(ShaderValidationRefusal.BundleLayoutMismatch, ex.Reason);
            Assert.Equal("step", ex.Label);
            Assert.Equal(set, ex.Set);
            Assert.Equal(binding, ex.Binding);
        }
    }
}
