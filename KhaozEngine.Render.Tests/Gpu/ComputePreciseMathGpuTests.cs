using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    [Collection("NativeDeviceLifecycle")]
    public sealed class ComputePreciseMathGpuTests
    {
        const int GroupWidth = 8;
        const uint Poison = 0xdeadbeefu;
        const uint NegativeZero = 0x80000000u;

        internal static GpuComputeProgram Program(bool precise)
            => GpuShaderBundle.FromAssembly(typeof(ComputePreciseMathGpuTests).Assembly)
                .GetCompute(precise ? "compute-precision.precise" : "compute-precision.default");

        internal static GpuResourceLayoutDescription Layout => new(
            new GpuResourceLayoutElement("InputBuf", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Compute),
            new GpuResourceLayoutElement("ResultBuf", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute));

        [GpuFact]
        public void DynamicArithmeticPreservesIeeeZeroNaNAndInfinity()
        {
            var words = new uint[3 * GroupWidth * 4];
            for (int i = 0; i < PreciseMathShaders.IeeeRows.Length; i++)
            {
                var row = PreciseMathShaders.IeeeRows[i];
                words[i * 4] = row.Op;
                words[i * 4 + 1] = row.Left;
                words[i * 4 + 2] = row.Right;
            }

            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            uint[] actual = RunCompute(gpu.GpuDevice, Program(precise: true), words, expectedPrecise: true);
            for (int i = 0; i < PreciseMathShaders.IeeeRows.Length; i++)
            {
                uint? expected = PreciseMathShaders.IeeeRows[i].Result;
                Assert.True(expected.HasValue ? actual[i] == expected.Value
                    : (actual[i] & 0x7f800000u) == 0x7f800000u && (actual[i] & 0x007fffffu) != 0,
                    $"IEEE row {i}: expected {expected?.ToString("x8") ?? "NaN"}, actual {actual[i]:x8}");
            }
        }

        [GpuTheory]
        [InlineData(false)]
        [InlineData(true)]
        public void BundledComputeUsesItsPolicyForRuntimeMultiplyAdd(bool precise)
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            var words = new uint[GroupWidth * 4];
            for (int i = 0; i < GroupWidth; i++)
            {
                words[i * 4] = 3;
                words[i * 4 + 1] = 0x40c00000u;
                words[i * 4 + 2] = 0x40e00000u;
                words[i * 4 + 3] = 0x3f800000u;
            }
            // The exact product is 1 - 2^-46. Rounded before adding -1, it yields +0.
            words[5] = 0x3f800001u;
            words[6] = 0x3f7ffffeu;
            words[7] = 0xbf800000u;
            uint[] actual = RunCompute(gpu.GpuDevice, Program(precise), words, expectedPrecise: precise);
            Assert.Equal(0x422c0000u, actual[0]);
            Assert.True(precise ? actual[1] == 0u : actual[1] is 0u or 0xa8800000u,
                $"Runtime multiply-add produced {actual[1]:x8} for PreciseMath={precise}.");
            for (int i = 2; i < actual.Length; i++)
                Assert.Equal(0x422c0000u, actual[i]);
        }

        [GpuFact]
        public void ScalarMultiplyAddPreservesNegativeZero()
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            var program = GpuShaderBundle.FromAssembly(typeof(ComputePreciseMathGpuTests).Assembly)
                .GetCompute("landing12Compute.scalar-precise");
            uint[] actual = RunCompute(gpu.GpuDevice, program, [NegativeZero, 0x3f800000u, NegativeZero],
                expectedPrecise: true, wordsPerResult: 3, groupWidth: 1);
            Assert.Equal(NegativeZero, Assert.Single(actual));
        }

        static uint[] RunCompute(IGpuDevice device, GpuComputeProgram program, uint[] words, bool expectedPrecise,
            int wordsPerResult = 4, uint groupWidth = GroupWidth)
        {
            Assert.Equal(expectedPrecise, program.PreciseMath);
            IGpuResourceFactory factory = device.Factory;
            var poison = new uint[words.Length / wordsPerResult];
            Array.Fill(poison, Poison);
            using IGpuBuffer inputs = factory.CreateBuffer(new GpuBufferDescription(
                (uint)words.Length * sizeof(uint), GpuBufferUsage.StructuredBufferReadOnly, sizeof(uint)));
            using IGpuBuffer results = factory.CreateBuffer(new GpuBufferDescription(
                (uint)poison.Length * sizeof(uint), GpuBufferUsage.StructuredBufferReadWrite, sizeof(uint)));
            device.UpdateBuffer(inputs, 0, words);
            device.UpdateBuffer(results, 0, poison);
            using IGpuResourceLayout layout = factory.CreateResourceLayout(Layout);
            using IGpuResourceSet set = factory.CreateResourceSet(new GpuResourceSetDescription(layout, inputs, results));
            using IGpuComputeShader shader = factory.CreateComputeShader(program);
            Assert.Equal((groupWidth, 1u, 1u), (shader.ThreadGroupSizeX, shader.ThreadGroupSizeY, shader.ThreadGroupSizeZ));
            using IGpuComputePipeline pipeline = factory.CreateComputePipeline(new GpuComputePipelineDescription(shader, layout));
            var identity = Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline).ConstructionIdentity;
            AssertEffectivePolicy(device.Backend, identity, expectedPrecise);
            using IGpuCommandList commands = factory.CreateCommandList();
            commands.Begin();
            commands.SetComputePipeline(pipeline);
            commands.SetComputeResourceSet(0, set);
            commands.Dispatch((uint)poison.Length / groupWidth, 1, 1);
            commands.End();
            device.Submit(commands);
            device.WaitForIdle();
            return GpuReadback.ReadBuffer<uint>(device, results, poison.Length);
        }

        static void AssertEffectivePolicy(GpuBackendKind backend, GpuPipelineConstructionIdentity identity, bool precise)
        {
            switch (backend)
            {
                case GpuBackendKind.VulkanNative:
                    var stage = Assert.Single(identity.Stages);
                    Assert.Equal(!precise, stage.SourceSha256.Sha256 == stage.ShaderArtifactSha256.Sha256);
                    break;
                case GpuBackendKind.MetalNative:
                    Assert.Contains(precise ? ";fastMath=0;" : ";fastMath=1;", identity.CompilerFlags);
                    break;
                case GpuBackendKind.Direct3D11Native:
                    const string prefix = "Flags1=0x";
                    int start = identity.CompilerFlags.IndexOf(prefix, StringComparison.Ordinal);
                    Assert.True(start >= 0);
                    uint flags = Convert.ToUInt32(identity.CompilerFlags.Substring(start + prefix.Length, 8), 16);
                    Assert.Equal(precise, (flags & 0x00002000u) != 0);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(backend), backend, null);
            }
        }

        [GpuFact]
        public void VertexKeepsSeparateMultiplyAdd()
            => VerifyVertexMultiplyAdd([0x3f800001u, 0x3f7ffffeu, 0xbf800000u], [0, 255, 0, 255], verifyCompilePolicy: true);

        [GpuFact]
        public void VertexMultiplyAddPreservesNegativeZero()
            => VerifyVertexMultiplyAdd([NegativeZero, 0x3f800000u, NegativeZero], [0, 0, 255, 255], verifyCompilePolicy: false);

        static void VerifyVertexMultiplyAdd(uint[] words, byte[] expected, bool verifyCompilePolicy)
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            IGpuDevice device = gpu.GpuDevice;
            IGpuResourceFactory factory = device.Factory;
            using IGpuBuffer inputs = factory.CreateBuffer(new GpuBufferDescription(
                3 * sizeof(uint), GpuBufferUsage.StructuredBufferReadOnly, sizeof(uint)));
            device.UpdateBuffer(inputs, 0, words);
            using IGpuResourceLayout vertexLayout = factory.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("InputBuf", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Vertex)));
            using IGpuResourceSet vertexSet = factory.CreateResourceSet(new GpuResourceSetDescription(vertexLayout, inputs));
            using IGpuTexture target = factory.CreateTexture(GpuTextureDescription.Texture2D(
                16, 16, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using IGpuFramebuffer framebuffer = factory.CreateFramebuffer(null, target);

            var bundle = GpuShaderBundle.FromAssembly(typeof(ComputePreciseMathGpuTests).Assembly);
            var precise = bundle.Get("landing12Compute.vertex-precise");
            Assert.True(precise.VertexPreciseMath);
            GpuShaderProgram[] programs = [precise];
            if (verifyCompilePolicy)
            {
                var ordinary = bundle.Get("landing12Compute.vertex-default");
                Assert.False(ordinary.VertexPreciseMath);
                programs = [ordinary, precise, ordinary, precise];
            }
            var compiled = new HashSet<(string Source, bool FastMath)>();
            foreach (GpuShaderProgram program in programs)
            {
                using IGpuShaderSet pair = verifyCompilePolicy && ObservesCompiles(device)
                    ? CreateObservedShaders(device, program, compiled) : factory.CreateShaders(program);
                if (!program.VertexPreciseMath) continue;
                using IGpuPipeline graphicsPipeline = factory.CreateGraphicsPipeline(new GpuPipelineDescription
                {
                    BlendFactor = Vector4.Zero,
                    BlendAttachments = new[] { GpuBlendAttachment.OverrideBlend },
                    DepthStencil = GpuDepthStencilState.Disabled,
                    Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, false, false),
                    Topology = GpuPrimitiveTopology.TriangleList,
                    ResourceLayouts = new[] { vertexLayout },
                    ShaderSet = pair,
                    VertexLayouts = new List<GpuVertexLayoutDescription>(),
                    Outputs = framebuffer.Outputs,
                });
                using IGpuCommandList commands = factory.CreateCommandList();
                commands.Begin();
                commands.SetFramebuffer(framebuffer);
                commands.ClearColorTarget(0, Color.Black);
                commands.SetPipeline(graphicsPipeline);
                commands.SetGraphicsResourceSet(0, vertexSet);
                commands.Draw(3, 1, 0, 0);
                commands.End();
                device.Submit(commands);
                device.WaitForIdle();

                byte[] rgba = GpuReadback.ToRgba(device, target, 16, 16);
                int center = (8 * 16 + 8) * 4;
                byte[] centerRgba = { rgba[center], rgba[center + 1], rgba[center + 2], rgba[center + 3] };
                Assert.Equal(expected, centerRgba);
            }

            // A device may keep a library per source and policy, so only all programs together need every compile.
            if (verifyCompilePolicy && ObservesCompiles(device))
                Assert.Equal(programs.SelectMany(CompilePolicies).ToHashSet(), compiled);
        }

        [SupportedOSPlatformGuard("macos")]
        static bool ObservesCompiles(IGpuDevice device)
            => OperatingSystem.IsMacOS() && device.Backend == GpuBackendKind.MetalNative;

        static (string Source, bool FastMath)[] CompilePolicies(GpuShaderProgram program)
            => [(program.Vertex.Msl, !program.VertexPreciseMath), (program.Fragment.Msl, true)];

        [SupportedOSPlatform("macos")]
        static IGpuShaderSet CreateObservedShaders(IGpuDevice device, GpuShaderProgram program,
            HashSet<(string Source, bool FastMath)> compiled)
        {
            IGpuShaderSet? pair = null;
            try
            {
                var observed = MetalLibraryCompileObservation.Capture(device,
                    () => pair = device.Factory.CreateShaders(program));
                foreach (var options in observed)
                {
                    Assert.NotEqual(IntPtr.Zero, options.Handle);
                    var compile = (options.Source, options.FastMathEnabled!.Value);
                    Assert.Contains(compile, CompilePolicies(program));
                    compiled.Add(compile);
                }
                return pair!;
            }
            catch
            {
                pair?.Dispose();
                throw;
            }
        }
    }
}
