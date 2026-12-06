using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu
{
    public sealed partial class PreciseShaderCompileTests
    {
        static readonly GpuShaderCompileOptions Precise = new(PreciseMath: true);
        readonly ITestOutputHelper _output;

        public PreciseShaderCompileTests(ITestOutputHelper output) => _output = output;

        [Fact]
        public void VulkanFactoryRefusesPreciseShadersWithoutFloatControlsAndHandsCompiledOnesToTheDriverDeclared()
        {
            GpuShaderBundle bundle = GpuShaderBundle.FromAssembly(typeof(PreciseShaderCompileTests).Assembly);
            GpuShaderProgram preciseGraphics = bundle.Get("landing12Compute.vertex-precise");
            GpuComputeProgram preciseCompute = bundle.GetCompute("landing12Compute.scalar-precise");
            var fixture = new VulkanResourceFixture();
            var computeRefusal = Assert.Throws<GpuShaderPolicyUnsupportedException>(
                () => fixture.Factory.CreateComputeShader(preciseCompute));
            Assert.Equal(GpuShaderPolicyRefusal.FloatControlsUnavailable, computeRefusal.Reason);
            Assert.Equal(GpuShaderStages.Compute, computeRefusal.Stage);
            var graphicsRefusal = Assert.Throws<GpuShaderPolicyUnsupportedException>(
                () => fixture.Factory.CreateShaders(preciseGraphics));
            Assert.Equal(GpuShaderPolicyRefusal.FloatControlsUnavailable, graphicsRefusal.Reason);
            Assert.Equal(GpuShaderStages.Vertex, graphicsRefusal.Stage);
            Assert.Equal(GpuShaderPolicyRefusal.FloatControlsUnavailable, Assert.Throws<GpuShaderPolicyUnsupportedException>(
                () => fixture.Factory.CreateShaders(bundle.Get("sprite-precise"))).Reason);

            var supported = new VulkanResourceFixture(shaderFloatControls: true);
            try
            {
                using var ordinary = (VulkanComputeShader)fixture.Factory.CreateComputeShader(bundle.GetCompute("landing12Compute.scalar-default"));
                using var ordinaryGraphics = fixture.Factory.CreateShaders(bundle.Get("landing12Compute.vertex-default"));
                using var precise = (VulkanComputeShader)supported.Factory.CreateComputeShader(preciseCompute);
                using var pair = supported.Factory.CreateShaders(preciseGraphics);
                Assert.Equal((1u, 1u, 1u), (precise.ThreadGroupSizeX, precise.ThreadGroupSizeY, precise.ThreadGroupSizeZ));
                byte[] preciseComputeModule = DriverModule(supported, precise);
                byte[] preciseVertexModule = DriverModule(supported, pair, "vertex");
                AssertSignedZeroMode(preciseComputeModule);
                AssertSignedZeroMode(preciseVertexModule);
                AssertSeparateOperations(preciseComputeModule);
                AssertSeparateOperations(preciseVertexModule);
                Assert.False(SignedZeroDeclaration(DriverModule(fixture, ordinary)).Mode);
                Assert.False(SignedZeroDeclaration(DriverModule(fixture, ordinaryGraphics, "vertex")).Mode);
                Assert.False(SignedZeroDeclaration(DriverModule(supported, pair, "fragment")).Mode);

                using IGpuShaderSet preciseProgram = supported.Factory.CreateShaders(bundle.Get("sprite-precise"));
                using IGpuShaderSet ordinaryProgram = supported.Factory.CreateShaders(bundle.Get("sprite"));
                AssertSignedZeroMode(DriverModule(supported, preciseProgram, "vertex"));
                Assert.False(SignedZeroDeclaration(DriverModule(supported, preciseProgram, "fragment")).Mode);
                Assert.False(SignedZeroDeclaration(DriverModule(supported, ordinaryProgram, "vertex")).Mode);
            }
            finally
            {
                fixture.Modules.DestroyAll();
                supported.Modules.DestroyAll();
            }
        }

        // The module whose bytes the set's artifact digest names, so a digest over anything else finds none.
        static byte[] DriverModule(VulkanResourceFixture fixture, IGpuShaderSet set, string stage)
        {
            string? artifact = ((VulkanShaderSet)set).DiagnosticIdentity.Stages.Single(s => s.Stage == stage).ShaderArtifactSha256.Sha256;
            return Assert.Single(fixture.ShaderApi.Created, bytes => Convert.ToHexStringLower(SHA256.HashData(bytes)) == artifact);
        }

        static void AssertSignedZeroMode(byte[] spirv)
        {
            ReadOnlySpan<uint> words = MemoryMarshal.Cast<byte, uint>(spirv);
            (bool capability, bool extension, bool mode) = SignedZeroDeclaration(spirv);
            Assert.True(capability, "Missing SignedZeroInfNanPreserve capability");
            Assert.True(extension || words[1] >= 0x00010400u, "Float controls need their SPIR-V extension before 1.4");
            Assert.True(mode, "Missing SignedZeroInfNanPreserve 32 execution mode on entry point");
        }

        static (bool Capability, bool Extension, bool Mode) SignedZeroDeclaration(byte[] spirv)
        {
            ReadOnlySpan<uint> words = MemoryMarshal.Cast<byte, uint>(spirv);
            uint entry = 0;
            bool capability = false, extension = false, mode = false;
            for (int offset = 5; offset < words.Length;)
            {
                int length = (int)(words[offset] >> 16);
                uint opcode = words[offset] & 0xffffu;
                if (opcode == 15u) entry = words[offset + 2];
                if (opcode == 17u && words[offset + 1] == 4466u) capability = true;
                if (opcode == 10u)
                    extension |= System.Text.Encoding.UTF8.GetString(
                        MemoryMarshal.AsBytes(words.Slice(offset + 1, length - 1))).TrimEnd('\0') == "SPV_KHR_float_controls";
                if (opcode == 16u && length == 4 && words[offset + 1] == entry
                    && words[offset + 2] == 4461u && words[offset + 3] == 32u) mode = true;
                offset += length;
            }
            return (capability, extension, mode);
        }

        static HashSet<uint> NoContractionResults(byte[] spirv)
        {
            ReadOnlySpan<uint> words = MemoryMarshal.Cast<byte, uint>(spirv);
            Assert.True(words.Length >= 5);
            Assert.Equal(0x07230203u, words[0]);
            var decorated = new HashSet<uint>();
            for (int offset = 5; offset < words.Length;)
            {
                int length = (int)(words[offset] >> 16);
                Assert.True(length > 0 && offset + length <= words.Length);
                if ((words[offset] & 0xffffu) == 71u && length >= 3 && words[offset + 2] == 42u)
                    decorated.Add(words[offset + 1]);
                offset += length;
            }
            return decorated;
        }

        void AssertSeparateOperations(byte[] spirv)
        {
            HashSet<uint> decorated = NoContractionResults(spirv);
            foreach ((uint opcode, uint result) in RequireMultiplyAndAdd(spirv))
            {
                Assert.Contains(result, decorated);
                _output.WriteLine($"OpDecorate %{result} NoContraction (42), arithmetic opcode {opcode}");
            }
        }

        static List<(uint Opcode, uint Result)> RequireMultiplyAndAdd(byte[] spirv)
        {
            ReadOnlySpan<uint> words = MemoryMarshal.Cast<byte, uint>(spirv);
            Assert.True(words.Length >= 5);
            Assert.Equal(0x07230203u, words[0]);
            var arithmetic = new List<(uint Opcode, uint Result)>();
            for (int offset = 5; offset < words.Length;)
            {
                int length = (int)(words[offset] >> 16);
                Assert.True(length > 0 && offset + length <= words.Length);
                uint opcode = words[offset] & 0xffffu;
                if (opcode is 129u or 133u)
                    arithmetic.Add((opcode, words[offset + 2]));
                offset += length;
            }
            Assert.Single(arithmetic, op => op.Opcode == 129u);
            Assert.Single(arithmetic, op => op.Opcode == 133u);
            return arithmetic;
        }

        sealed class CacheDirectory : IDisposable
        {
            internal string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ke-precise-" + Guid.NewGuid().ToString("N"));
            public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true); }
        }
    }
}
