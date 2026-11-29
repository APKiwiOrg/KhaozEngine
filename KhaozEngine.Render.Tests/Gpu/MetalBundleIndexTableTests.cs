using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>A compiled program's bindings become the Metal index table its pipelines bind through.</summary>
    public sealed class MetalBundleIndexTableTests
    {
        static GpuShaderProgram Sprite()
            => GpuShaderBundle.FromAssembly(typeof(MetalBundleIndexTableTests).Assembly).Get("sprite");

        [Fact]
        public void The_sprite_bindings_become_index_entries_for_both_stages()
        {
            MetalShaderIndexTable table = MetalShaderIndexTable.FromEntries(Sprite().Bindings, "sprite");

            foreach (MetalShaderStage stage in new[] { MetalShaderStage.Vertex, MetalShaderStage.Fragment })
            {
                Assert.True(table.TryGetIndex(0, 0, stage, out MetalIndexTableEntry tex));
                Assert.Equal(new MetalIndexTableEntry(MetalIndexSpace.Texture, 0), tex);
                Assert.True(table.TryGetIndex(0, 1, stage, out MetalIndexTableEntry samp));
                Assert.Equal(new MetalIndexTableEntry(MetalIndexSpace.Sampler, 0), samp);
                Assert.True(table.TryGetIndex(1, 0, stage, out MetalIndexTableEntry vp));
                Assert.Equal(new MetalIndexTableEntry(MetalIndexSpace.Buffer, 0), vp);
            }
            Assert.False(table.TryGetIndex(1, 1, MetalShaderStage.Vertex, out _));
        }

        [Fact]
        public void The_index_is_the_bundled_metal_index_in_the_space_of_its_kind()
        {
            MetalShaderIndexTable table = MetalShaderIndexTable.FromEntries(
            [
                new GpuShaderBinding("Data", 0, 0, GpuResourceKind.StructuredBufferReadOnly, 3, 0),
                new GpuShaderBinding("Image", 0, 1, GpuResourceKind.TextureReadWrite, 2, 0),
                new GpuShaderBinding("Params", 1, 0, GpuResourceKind.UniformBuffer, 4, 1),
            ], "hand-built");

            Assert.True(table.TryGetIndex(0, 0, MetalShaderStage.Fragment, out MetalIndexTableEntry data));
            Assert.Equal(new MetalIndexTableEntry(MetalIndexSpace.Buffer, 3), data);
            Assert.True(table.TryGetIndex(0, 1, MetalShaderStage.Vertex, out MetalIndexTableEntry image));
            Assert.Equal(new MetalIndexTableEntry(MetalIndexSpace.Texture, 2), image);
            Assert.True(table.TryGetIndex(1, 0, MetalShaderStage.Vertex, out MetalIndexTableEntry parameters));
            Assert.Equal(new MetalIndexTableEntry(MetalIndexSpace.Buffer, 4), parameters);
        }

        [Fact]
        public void A_bundle_table_satisfies_the_declared_layout_shape()
        {
            MetalShaderIndexTable table = MetalShaderIndexTable.FromEntries(Sprite().Bindings, "sprite");

            table.RequireLayoutShape(
            [
                new GpuResourceLayoutDescription(
                    new GpuResourceLayoutElement("Tex", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
                    new GpuResourceLayoutElement("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment)),
                new GpuResourceLayoutDescription(
                    new GpuResourceLayoutElement("Vp", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex, dynamic: true)),
            ], "sprite");
        }

        [Fact]
        public void A_set_the_program_reads_nothing_from_is_an_empty_layout()
        {
            MetalShaderIndexTable table = MetalShaderIndexTable.FromEntries(
                [new GpuShaderBinding("Vp", 1, 0, GpuResourceKind.UniformBuffer, 0, 0)], "hand-built");

            table.RequireLayoutShape(
            [
                new GpuResourceLayoutDescription(),
                new GpuResourceLayoutDescription(
                    new GpuResourceLayoutElement("Vp", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex)),
            ], "hand-built");
        }

        [Theory]
        [InlineData(2, ShaderValidationRefusal.MetalBindingIndexInvalid)]
        [InlineData(0, ShaderValidationRefusal.MetalResourceUseDuplicate)]
        public void Bindings_that_do_not_form_a_layout_are_refused(int secondBinding, ShaderValidationRefusal reason)
        {
            ShaderValidationException refusal = Assert.Throws<ShaderValidationException>(
                () => MetalShaderIndexTable.FromEntries(
                [
                    new GpuShaderBinding("Tex", 0, 0, GpuResourceKind.TextureReadOnly, 0, 0),
                    new GpuShaderBinding("Samp", 0, secondBinding, GpuResourceKind.Sampler, 0, 0),
                ], "malformed"));

            Assert.Equal(reason, refusal.Reason);
            Assert.Equal("malformed", refusal.Label);
            Assert.Equal(0, refusal.Set);
            Assert.Equal(secondBinding, refusal.Binding);
        }
    }
}
