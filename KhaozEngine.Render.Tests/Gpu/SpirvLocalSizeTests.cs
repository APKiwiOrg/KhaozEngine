using System;
using System.Buffers.Binary;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Checks the binary workgroup-size reader with bundled compute modules.</summary>
    public sealed class SpirvLocalSizeTests
    {
        static readonly Lazy<GpuShaderBundle> Bundle = new(() =>
            GpuShaderBundle.FromAssembly(typeof(SpirvLocalSizeTests).Assembly));

        static byte[] Spirv(string variant) =>
            Bundle.Value.GetCompute("landing12Readers.local-size", variant).Compute.Spirv.ToArray();

        [Theory]
        [InlineData("wide", 256u, 1u, 1u)]
        [InlineData("square", 8u, 8u, 1u)]
        [InlineData("volume", 4u, 2u, 3u)]
        [InlineData("single", 1u, 1u, 1u)]
        public void ReadsTheDeclaredWorkgroupSize(string variant, uint x, uint y, uint z)
        {
            byte[] spirv = Spirv(variant);
            Assert.Equal((x, y, z), SpirvLocalSize.Parse(spirv, "t"));
        }

        [Fact]
        public void AnOmittedWorkgroupSizeDefaultsToOneByOneByOne()
        {
            byte[] spirv = Spirv("default");
            Assert.Equal((1u, 1u, 1u), SpirvLocalSize.Parse(spirv, "t"));
        }

        // A real module whose ONLY defect is its magic number. Without the magic check these bytes parse to 64x1x1,
        // so the refusal cannot come from the missing-LocalSize or truncation throws, which share the exception type.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void NonSpirvBytesAreRejectedByTheMagicNumber(bool decorations)
        {
            byte[] module = Spirv("malformation-control");
            Assert.Equal((64u, 1u, 1u), SpirvLocalSize.Parse(module, "t"));
            var notSpirv = (byte[])module.Clone();
            notSpirv[0] ^= 0xFF;
            var error = Assert.Throws<ShaderValidationException>(() => Read(notSpirv, decorations));
            Assert.Equal(ShaderValidationRefusal.SpirvMagicInvalid, error.Reason);
            Assert.Equal("t", error.Label);
            Assert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(notSpirv), error.ActualMagic);
            Assert.Equal(0x07230203u, error.ExpectedMagic);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ATruncatedModuleIsRejectedRatherThanReadPastTheEnd(bool decorations)
        {
            byte[] spirv = Spirv("malformation-control");
            var truncated = spirv[..24];
            var error = Assert.Throws<ShaderValidationException>(() => Read(truncated, decorations));
            Assert.Equal(ShaderValidationRefusal.SpirvInstructionMalformed, error.Reason);
            Assert.Equal("t", error.Label);
            Assert.Equal(5, error.WordOffset);
            Assert.Equal((int)(BinaryPrimitives.ReadUInt32LittleEndian(truncated.AsSpan(20)) >> 16), error.WordCount);
            Assert.Equal(6, error.ModuleWordCount);
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, true)]
        [InlineData(false, false)]
        [InlineData(true, false)]
        public void InvalidModuleLengthsNameTheirLayout(bool decorations, bool shortHeader)
        {
            byte[] module = Spirv("malformation-control");
            Read(module, decorations);
            byte[] invalid = shortHeader ? module[..16] : [.. module, (byte)0];

            var error = Assert.Throws<ShaderValidationException>(() => Read(invalid, decorations));
            Assert.Equal(ShaderValidationRefusal.SpirvLengthInvalid, error.Reason);
            Assert.Equal("t", error.Label);
            Assert.Equal(shortHeader ? 16 : module.Length + 1, error.ByteLength);
            Assert.Equal(20, error.MinimumHeaderBytes);
            Assert.Equal(4, error.WordBytes);
        }

        [Theory]
        [InlineData(false, ShaderValidationRefusal.ComputeLocalSizeMissing)]
        [InlineData(true, ShaderValidationRefusal.ComputeLocalSizeSpecialized)]
        public void ExternalModulesMustDeclareALiteralLocalSize(bool specialized, ShaderValidationRefusal reason)
        {
            uint[] words = specialized
                ? [0x07230203, 0x00010000, 0, 8, 0, (6u << 16) | 331u, 1, 38, 2, 3, 4]
                : [0x07230203, 0x00010000, 0, 8, 0];
            var bytes = new byte[words.Length * 4];
            for (int i = 0; i < words.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), words[i]);
            var error = Assert.Throws<ShaderValidationException>(() => SpirvLocalSize.Parse(bytes, "external"));
            Assert.Equal(reason, error.Reason);
            Assert.Equal("external", error.Label);
            if (specialized) Assert.Equal("LocalSizeId", error.ExecutionMode);
        }

        static void Read(byte[] bytes, bool decorations)
        {
            if (decorations) _ = SpirvResourceDecorations.Read(bytes, "t");
            else _ = SpirvLocalSize.Parse(bytes, "t");
        }
    }
}
