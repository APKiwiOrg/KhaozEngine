using System;
using System.Buffers.Binary;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Render3D.Internal;
using Silk.NET.Shaderc;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Device-free checks for Vulkan shader admission, module sharing and lifetime.</summary>
    public sealed class VulkanShaderPathTests
    {
        const string VertGlsl =
            "#version 450\nlayout(location=0) in vec3 P;\nvoid main(){gl_Position=vec4(P,1);}";

        // ---- the pinned front-end options (V-S2) ---------------------------------------------------------

        // ---- module dedup (V-S7) -------------------------------------------------------------------------

        /// <summary>
        /// TWO PROGRAMS SHARING A STAGE SHARE ITS <c>VkShaderModule</c>, which is the whole of decision V-S7's
        /// module half. Asserted on the HANDLE and on the number of native creates, because a cache that returned
        /// the right handle after creating a second module would leak one for the device's life.
        /// </summary>
        [Fact]
        public void TwoProgramsWithTheSameVertexPayload_ShareOneModule()
        {
            var api = new FakeVulkanShaderApi();
            var cache = new VulkanShaderModuleCache(api);

            using var first = VulkanShaderSet.FromSpirv(cache, GraphicsProgram());
            using var second = VulkanShaderSet.FromSpirv(cache, GraphicsProgram("half-color"));

            Assert.Equal(first.VertexModule, second.VertexModule);
            Assert.NotEqual(first.FragmentModule, second.FragmentModule);
            Assert.Equal(3, api.Created.Count);
            Assert.Equal(4, cache.RequestCount);
            Assert.Equal(3, cache.DistinctModuleCount);
        }

        /// <summary>The bundled temporal passes reuse one Vulkan fullscreen vertex module.</summary>
        [Fact]
        public void TheShippedFullscreenPasses_ShareOneVertexModule()
        {
            var api = new FakeVulkanShaderApi();
            var cache = new VulkanShaderModuleCache(api);

            GpuShaderProgram[] fullscreen = TemporalDxbcCapture.ProductionPrograms().ToArray();
            Assert.NotEmpty(fullscreen);

            ulong[] vertexModules = fullscreen
                .Select(p => VulkanShaderSet.FromSpirv(cache, p).VertexModule)
                .Distinct()
                .ToArray();

            Assert.Single(vertexModules);
        }

        /// <summary>
        /// DISPOSAL DESTROYS NOTHING, which looks like an oversight and is decision V-S7. A module is shared by
        /// every program compiled from the same SPIR-V, so ending a handle in a wrapper would leave the other
        /// programs naming a destroyed object. The same rule <c>VulkanResourceLayout</c> already applies to a
        /// shared <c>VkDescriptorSetLayout</c>.
        /// </summary>
        [Fact]
        public void DisposingAShaderSet_DestroysNothing()
        {
            var api = new FakeVulkanShaderApi();
            var cache = new VulkanShaderModuleCache(api);

            var set = VulkanShaderSet.FromSpirv(cache, GraphicsProgram());
            set.Dispose();
            set.Dispose();

            Assert.True(set.IsDisposed);
            Assert.Empty(api.Destroyed);
            Assert.Equal(2, cache.DistinctModuleCount);
        }

        /// <summary>
        /// AND THE CACHE ENDS THEM ALL, ONCE, which is the other half: the device's teardown window is the only
        /// place a module is destroyed, and a second call there destroys nothing rather than double-destroying.
        /// </summary>
        [Fact]
        public void TheCacheDestroysEveryModuleAtTeardown_AndIsIdempotent()
        {
            var api = new FakeVulkanShaderApi();
            var cache = new VulkanShaderModuleCache(api);

            using var set = VulkanShaderSet.FromSpirv(cache, GraphicsProgram());
            using var compute = VulkanComputeShader.FromSpirv(cache, ComputeProgram());

            Assert.Equal(3, cache.DestroyAll());
            Assert.Equal(3, api.Destroyed.Count);
            Assert.Equal(0, cache.DistinctModuleCount);

            Assert.Equal(0, cache.DestroyAll());
            Assert.Equal(3, api.Destroyed.Count);
        }

        /// <summary>The teardown line reports the hit rate, which is what makes the dedup observable in a log
        /// rather than only in a test.</summary>
        [Fact]
        public void TheTeardownDescription_ReportsStagesAgainstModules()
        {
            var cache = new VulkanShaderModuleCache(new FakeVulkanShaderApi());
            using var first = VulkanShaderSet.FromSpirv(cache, GraphicsProgram());
            using var second = VulkanShaderSet.FromSpirv(cache, GraphicsProgram());

            Assert.Equal("4 shader stages shared 2 VkShaderModules", cache.Describe());
        }

        // ---- the two wrappers ----------------------------------------------------------------------------

        /// <summary>
        /// THE COMPUTE WORKGROUP SIZE COMES OFF THE MODULE, not off a caller. Vulkan takes it from the SPIR-V and
        /// ignores anything a description carries, so a caller-supplied copy that disagreed would be invisible on
        /// this backend and would produce wrong results on Metal, which is the one backend that reads it.
        /// </summary>
        [Fact]
        public void AComputeShader_ReportsTheWorkgroupSizeItsSourceDeclares()
        {
            var cache = new VulkanShaderModuleCache(new FakeVulkanShaderApi());
            using var compute = VulkanComputeShader.FromSpirv(cache, ComputeProgram());

            Assert.Equal(8u, compute.ThreadGroupSizeX);
            Assert.Equal(4u, compute.ThreadGroupSizeY);
            Assert.Equal(2u, compute.ThreadGroupSizeZ);
            Assert.NotEqual(0ul, compute.Module);
        }

        /// <summary>
        /// The seam's own two members hand back real objects now, rather than refusing by naming this row. That is
        /// asserted through <c>IGpuResourceFactory</c> rather than on the wrappers directly, because the refusal
        /// this replaces was on the factory and a reader checking whether the row landed looks there.
        /// </summary>
        [Fact]
        public void TheResourceFactory_CreatesShaderSetsAndComputeShaders()
        {
            var fixture = new VulkanResourceFixture();
            GpuShaderProgram graphics = GraphicsProgram();
            GpuComputeProgram workload = ComputeProgram();

            using IGpuShaderSet set = fixture.Factory.CreateShaders(graphics);
            using IGpuComputeShader compute = fixture.Factory.CreateComputeShader(workload);

            Assert.IsType<VulkanShaderSet>(set);
            Assert.Equal(8u, compute.ThreadGroupSizeX);
            Assert.Equal(3, fixture.Modules.DistinctModuleCount);
            Assert.Contains(fixture.ShaderApi.Created, bytes => graphics.Vertex.Spirv.Span.SequenceEqual(bytes));
            Assert.Contains(fixture.ShaderApi.Created, bytes => graphics.Fragment.Spirv.Span.SequenceEqual(bytes));
            Assert.Contains(fixture.ShaderApi.Created, bytes => workload.Compute.Spirv.Span.SequenceEqual(bytes));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(7)]
        [InlineData(4)]
        [InlineData(21)]
        public void ShaderModuleCacheRejectsIncompleteSpirv(int length)
        {
            var api = new FakeVulkanShaderApi();
            var cache = new VulkanShaderModuleCache(api);
            var program = GpuShaderBundle.FromAssembly(typeof(GpuShaderProgram).Assembly).Get("scaledCopy");

            AssertSpirvLengthRefused(length, () => cache.GetOrCreate(new byte[length]));
            Assert.Empty(api.Created);
            Assert.NotEqual(0ul, cache.GetOrCreate(program.Vertex.Spirv.Span));
        }

        [Theory]
        [InlineData(4, true)]
        [InlineData(21, false)]
        public void CompiledShaderValidationPrecedesRewritingAndModuleCreation(int length, bool invalidVertex)
        {
            var cache = new VulkanShaderModuleCache(new FakeVulkanShaderApi());
            var source = GpuShaderBundle.FromAssembly(typeof(GpuShaderProgram).Assembly).Get("scaledCopy");
            var stage = invalidVertex ? source.Vertex : source.Fragment;
            var malformed = new GpuShaderStageCode(stage.EntryPoint, stage.Spirv[..length], stage.Msl, stage.Hlsl);
            var invalid = new GpuShaderProgram(source.Id, source.Variant, true,
                invalidVertex ? malformed : source.Vertex, invalidVertex ? source.Fragment : malformed, source.Bindings);

            AssertSpirvLengthRefused(length, () => VulkanShaderSet.FromSpirv(cache, invalid));
            Assert.Equal(0, cache.DistinctModuleCount);
            using var control = VulkanShaderSet.FromSpirv(cache, source);
            Assert.NotEqual(0ul, control.VertexModule);
            Assert.NotEqual(0ul, control.FragmentModule);
        }

        [Theory]
        [InlineData(4)]
        [InlineData(21)]
        public void PreciseSpirvRewriteRefusesIncompleteWordsBeforeParsing(int length)
        {
            var program = GpuShaderBundle.FromAssembly(typeof(GpuShaderProgram).Assembly).Get("scaledCopy");
            var bytes = program.Vertex.Spirv.ToArray();

            AssertSpirvLengthRefused(length, () => SpirvPreciseMath.Declare(bytes[..length]));
            Assert.True(SpirvPreciseMath.Declare(bytes).Length >= bytes.Length);
        }

        [Theory]
        [InlineData(5, 1, new uint[] { (1u << 16) | 17u })]
        [InlineData(5, 1, new uint[] { (1u << 16) | 17u, (2u << 16) | 17u, 1u })]
        [InlineData(7, 3, new uint[] { (2u << 16) | 17u, 1u, (3u << 16) | 15u, 0u, 1u })]
        [InlineData(5, 2, new uint[] { (2u << 16) | 17u })]
        [InlineData(5, 1, new uint[] { (1u << 16) | 10u })]
        [InlineData(5, 2, new uint[] { (2u << 16) | 16u, 1u })]
        [InlineData(5, 3, new uint[] { (3u << 16) | 16u, 1u, 4461u })]
        public void PreciseSpirvRewriteIdentifiesMalformedInstructions(int offset, int count, uint[] instructions)
        {
            uint[] words = [0x07230203u, 0x00010000u, 0u, 2u, 0u, .. instructions];
            var bytes = new byte[words.Length * sizeof(uint)];
            for (int index = 0; index < words.Length; index++)
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index * sizeof(uint)), words[index]);

            var failure = Assert.Throws<ShaderValidationException>(() => SpirvPreciseMath.Declare(bytes));
            Assert.Equal(ShaderValidationRefusal.SpirvInstructionMalformed, failure.Reason);
            Assert.Equal("SPIR-V", failure.Label);
            Assert.Equal(offset, failure.WordOffset);
            Assert.Equal(count, failure.WordCount);
            Assert.Equal(words.Length, failure.ModuleWordCount);
        }

        static GpuShaderProgram GraphicsProgram(string variant = "")
            => GpuShaderBundle.FromAssembly(typeof(VulkanShaderPathTests).Assembly).Get("landing12Vulkan.graphics", variant);

        static GpuComputeProgram ComputeProgram()
            => GpuShaderBundle.FromAssembly(typeof(VulkanShaderPathTests).Assembly).GetCompute("landing12Vulkan.compute");

        static void AssertSpirvLengthRefused(int length, Action operation)
        {
            var failure = Assert.Throws<ShaderValidationArgumentException>(operation);
            Assert.IsAssignableFrom<ArgumentException>(failure);
            Assert.Equal("spirv", failure.ParamName);
            Assert.Equal(ShaderValidationRefusal.SpirvLengthInvalid, failure.Reason);
            Assert.Equal(length, failure.ByteLength);
            Assert.Equal(4, failure.WordBytes);
        }
    }
}
