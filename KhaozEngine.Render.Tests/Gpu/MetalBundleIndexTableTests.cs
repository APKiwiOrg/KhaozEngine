using System;
using System.Security.Cryptography;
using System.Text;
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
        [InlineData(2, ShaderValidationRefusal.MetalBindingIndexInvalid, null)]
        [InlineData(0, ShaderValidationRefusal.MetalResourceUseDuplicate, null)]
        [InlineData(2, ShaderValidationRefusal.MetalBindingIndexInvalid, GpuShaderStages.Compute)]
        [InlineData(0, ShaderValidationRefusal.MetalResourceUseDuplicate, GpuShaderStages.Compute)]
        public void Bindings_that_do_not_form_a_layout_are_refused(int secondBinding, ShaderValidationRefusal reason,
            GpuShaderStages? stage)
        {
            GpuShaderBinding[] bindings =
            [
                new GpuShaderBinding("Tex", 0, 0, GpuResourceKind.TextureReadOnly, 0, 0),
                new GpuShaderBinding("Samp", 0, secondBinding, GpuResourceKind.Sampler, 0, 0),
            ];
            ShaderValidationException refusal = Assert.Throws<ShaderValidationException>(() => stage == GpuShaderStages.Compute
                ? MetalShaderIndexTable.FromComputeEntries(bindings, "malformed")
                : MetalShaderIndexTable.FromEntries(bindings, "malformed"));

            Assert.Equal(reason, refusal.Reason);
            Assert.Equal("malformed", refusal.Label);
            Assert.Equal(0, refusal.Set);
            Assert.Equal(secondBinding, refusal.Binding);
            Assert.Equal(stage, refusal.Stage);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void The_bundled_kernel_preserves_indices_group_axes_and_observed_compile_policy(bool fastMathEnabled)
        {
            var liveness = new FakeMetalDeviceLiveness();
            GpuComputeProgram program = ComputeProgram();
            MetalMslProgram msl = MetalBundledProgram.Msl(program);
            Assert.Equal(new MetalMslStage(MetalShaderStage.Compute, "wideKernel", program.Compute.Msl), Assert.Single(msl.Stages));

            MetalComputeShader kernel = ComputeShader(liveness, program, msl, fastMathEnabled);
            var description = new GpuComputePipelineDescription(kernel, ComputeLayouts(liveness, wrongSlot: false));
            (MetalComputeShader shader, MetalResourceLayout[] layouts) = MetalComputePipeline.Check(liveness, description);
            var pipeline = new MetalComputePipeline(liveness, shader, layouts, default);

            (int Set, int Binding, MetalIndexTableEntry Entry)[] expected =
            [
                (0, 0, new(MetalIndexSpace.Buffer, 0)),
                (0, 1, new(MetalIndexSpace.Buffer, 3)),
                (1, 0, new(MetalIndexSpace.Buffer, 15)),
                (1, 1, new(MetalIndexSpace.Texture, 0)),
                (1, 2, new(MetalIndexSpace.Sampler, 0)),
            ];
            foreach (var (set, binding, entry) in expected)
            {
                Assert.True(pipeline.Table.TryGetIndex(set, binding, MetalShaderStage.Compute, out var actual));
                Assert.Equal(entry, actual);
                Assert.False(pipeline.Table.TryGetIndex(set, binding, MetalShaderStage.Vertex, out _));
                Assert.False(pipeline.Table.TryGetIndex(set, binding, MetalShaderStage.Fragment, out _));
            }

            Assert.Same(program, pipeline.Shader.Program);
            Assert.Equal((8u, 4u, 2u), (pipeline.Shader.ThreadGroupSizeX, pipeline.Shader.ThreadGroupSizeY,
                pipeline.Shader.ThreadGroupSizeZ));
            var identity = pipeline.ConstructionIdentity;
            Assert.Equal((8u, 4u, 2u), (identity.LocalSizeX, identity.LocalSizeY, identity.LocalSizeZ));
            var stage = Assert.Single(identity.Stages);
            Assert.Equal(("compute", "wideKernel"), (stage.Stage, stage.EntryPoint));
            Assert.Equal(new GpuDiagnosticDigest(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(program.Compute.Msl))),
                "khaozengine.bundle-msl/1", GpuDiagnosticStatus.Available, null), stage.SourceSha256);
            Assert.Equal(GpuDiagnosticStatus.Unsupported, stage.ShaderArtifactSha256.Status);
            Assert.Contains("program=hand-built,variant=wide", identity.CompilerFlags);
            Assert.Contains(fastMathEnabled ? ";fastMath=1;" : ";fastMath=0;", identity.CompilerFlags);
            var ordinary = new MetalComputePipeline(liveness, ComputeShader(liveness, program, msl), layouts, default);
            Assert.Equal(fastMathEnabled, identity.CodeGenerationSha256 == ordinary.ConstructionIdentity.CodeGenerationSha256);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Bundled_compute_checks_layout_shape_before_metal_creation(bool wrongSlot)
        {
            var liveness = new FakeMetalDeviceLiveness();
            GpuComputeProgram program = ComputeProgram();
            MetalComputeShader shader = ComputeShader(liveness, program, MetalBundledProgram.Msl(program));
            var description = new GpuComputePipelineDescription(shader, ComputeLayouts(liveness, wrongSlot));

            if (!wrongSlot)
            {
                Assert.Same(shader, MetalComputePipeline.Check(liveness, description).Shader);
                return;
            }

            var refusal = Assert.Throws<ShaderValidationException>(() => MetalComputePipeline.Check(liveness, description));
            Assert.Equal(ShaderValidationRefusal.BundleLayoutMismatch, refusal.Reason);
            Assert.Equal("hand-built", refusal.Label);
            Assert.Equal(1, refusal.Set);
            Assert.Equal(1, refusal.Binding);
        }

        [Theory]
        [InlineData(GpuResourceKind.UniformBuffer)]
        [InlineData(GpuResourceKind.StructuredBufferReadOnly)]
        [InlineData(GpuResourceKind.StructuredBufferReadWrite)]
        public void Bundled_compute_refuses_buffer_indices_above_fifteen(GpuResourceKind kind)
        {
            var refusal = Assert.Throws<ShaderValidationException>(() => MetalShaderIndexTable.FromComputeEntries(
                [new GpuShaderBinding("Buffer", 1, 0, kind, 16, 0)], "over-limit"));

            Assert.Equal(ShaderValidationRefusal.MetalBundleBufferIndexOutOfRange, refusal.Reason);
            Assert.Equal("over-limit", refusal.Label);
            Assert.Equal(1, refusal.Set);
            Assert.Equal(0, refusal.Binding);
            Assert.Equal(16, refusal.ArgumentIndex);
            Assert.Equal(GpuShaderStages.Compute, refusal.Stage);
        }

        [Fact]
        public void Bundled_compute_refuses_two_bindings_with_the_same_native_buffer_slot()
        {
            var refusal = Assert.Throws<ShaderValidationException>(() => MetalShaderIndexTable.FromComputeEntries(
            [
                new GpuShaderBinding("Constants", 0, 0, GpuResourceKind.UniformBuffer, 2, 0),
                new GpuShaderBinding("Output", 1, 0, GpuResourceKind.StructuredBufferReadWrite, 2, 0),
            ], "collision"));

            Assert.Equal(ShaderValidationRefusal.MetalResourceUseDuplicate, refusal.Reason);
            Assert.Equal("collision", refusal.Label);
            Assert.Equal(1, refusal.Set);
            Assert.Equal(0, refusal.Binding);
            Assert.Equal("buffer", refusal.Space);
            Assert.Equal(2, refusal.ArgumentIndex);
            Assert.Equal(GpuShaderStages.Compute, refusal.Stage);
        }

        static GpuComputeProgram ComputeProgram()
            => new("hand-built", "wide",
                new GpuShaderStageCode("wideKernel", default, "kernel void wideKernel() {}", ""),
                [
                    new GpuShaderBinding("Constants", 0, 0, GpuResourceKind.UniformBuffer, 0, 0),
                    new GpuShaderBinding("Input", 0, 1, GpuResourceKind.StructuredBufferReadOnly, 3, 0),
                    new GpuShaderBinding("Output", 1, 0, GpuResourceKind.StructuredBufferReadWrite, 15, 0),
                    new GpuShaderBinding("Image", 1, 1, GpuResourceKind.TextureReadWrite, 0, 1),
                    new GpuShaderBinding("Sampler", 1, 2, GpuResourceKind.Sampler, 0, 0),
                ], 8, 4, 2);

        static MetalComputeShader ComputeShader(FakeMetalDeviceLiveness liveness, GpuComputeProgram program,
            MetalMslProgram msl, bool fastMathEnabled = true)
            => MetalBundledProgram.ComputeShader(liveness,
                new MetalCompiledStage(MetalShaderStage.Compute, default, default) { NativeFastMathEnabled = fastMathEnabled },
                msl.Table, program, effective: null);

        static IGpuResourceLayout[] ComputeLayouts(FakeMetalDeviceLiveness liveness, bool wrongSlot)
            =>
            [
                new MetalResourceLayout(liveness, new GpuResourceLayoutDescription(
                    new GpuResourceLayoutElement("Constants", GpuResourceKind.UniformBuffer, GpuShaderStages.Compute),
                    new GpuResourceLayoutElement("Input", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Compute))),
                new MetalResourceLayout(liveness, new GpuResourceLayoutDescription(
                    new GpuResourceLayoutElement("Output", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute),
                    new GpuResourceLayoutElement("Image", wrongSlot ? GpuResourceKind.TextureReadOnly
                        : GpuResourceKind.TextureReadWrite, GpuShaderStages.Compute),
                    new GpuResourceLayoutElement("Sampler", GpuResourceKind.Sampler, GpuShaderStages.Compute))),
            ];
    }
}
