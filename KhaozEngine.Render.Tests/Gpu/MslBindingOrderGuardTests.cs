using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    public sealed class MslBindingOrderGuardTests
    {
        [Theory]
        [InlineData("dead-stripped", new[] { 0, 2, 3 }, new[] { 0, 1, 2, 0 })]
        [InlineData("storage", new[] { 0, 1, 2 }, new[] { 0, 0, 0 })]
        [InlineData("resource-free-vertex", new[] { 0, 1, 2 }, new[] { 0, 0, 0 })]
        public void BundledMixedLayoutsKeepTheDeclaredMetalSlots(string variant, int[] active, int[] metalSlots)
        {
            var program = GpuShaderBundle.FromAssembly(typeof(MslBindingOrderGuardTests).Assembly)
                .Get("landing12Readers.metal-layout", variant);
            Assert.Empty(new SpirvStageLayout(program.Vertex.Spirv.Span).ActiveBindings());
            Assert.Equal(active.Select(binding => (0u, (uint)binding)),
                new SpirvStageLayout(program.Fragment.Spirv.Span).ActiveBindings());
            Assert.Equal(metalSlots, program.Bindings.Select(binding => binding.MetalIndex));

            var table = MetalBundledProgram.Msl(program).Table;
            foreach (int binding in active)
            {
                Assert.True(table.TryGetIndex(0, binding, MetalShaderStage.Fragment, out var slot));
                Assert.Equal(metalSlots[binding], slot.Index);
            }

            AssertEmittedArguments(program.Vertex, "vertex", []);
            AssertEmittedArguments(program.Fragment, "fragment", ExpectedFragmentArguments(variant));
        }

        [Fact]
        public void EmittedMetalArgumentCheckCatchesAResourceInTheWrongSlot()
        {
            const string variant = "dead-stripped";
            var bundle = GpuShaderBundle.FromAssembly(typeof(MslBindingOrderGuardTests).Assembly);
            var fragment = bundle.Get("landing12Readers.metal-layout", variant).Fragment;
            var expected = ExpectedFragmentArguments(variant);
            AssertEmittedArguments(fragment, "fragment", expected);

            string msl = fragment.Msl.Replace("[[texture(2)]]", "[[texture(1)]]", StringComparison.Ordinal);
            Assert.NotEqual(fragment.Msl, msl);
            var wrongSlot = new GpuShaderStageCode(fragment.EntryPoint, fragment.Spirv, msl, fragment.Hlsl);
            Assert.Throws<Xunit.Sdk.EqualException>(() => AssertEmittedArguments(wrongSlot, "fragment", expected));
        }

        [Fact]
        public void EmittedMetalArgumentCheckCatchesAnExtraResourceWithASpacedAttribute()
        {
            const string variant = "dead-stripped";
            var bundle = GpuShaderBundle.FromAssembly(typeof(MslBindingOrderGuardTests).Assembly);
            var fragment = bundle.Get("landing12Readers.metal-layout", variant).Fragment;
            var expected = ExpectedFragmentArguments(variant);
            AssertEmittedArguments(fragment, "fragment", expected);

            string signatureStart = fragment.EntryPoint + "(";
            int signature = fragment.Msl.IndexOf(signatureStart, StringComparison.Ordinal);
            Assert.True(signature >= 0);
            string msl = fragment.Msl.Insert(signature + signatureStart.Length,
                "texture2d<float> NeverRead_1 [[ texture ( 1 ) ]], ");
            var extra = new GpuShaderStageCode(fragment.EntryPoint, fragment.Spirv, msl, fragment.Hlsl);
            Assert.Throws<Xunit.Sdk.EqualException>(() => AssertEmittedArguments(extra, "fragment", expected));
        }

        static EmittedArgument[] ExpectedFragmentArguments(string variant) => variant switch
        {
            "dead-stripped" => [new("texture", 0, "A"), new("texture", 2, "B"), new("sampler", 0, "S")],
            "storage" => [new("buffer", 0, "Values"), new("texture", 0, "T"), new("sampler", 0, "S")],
            "resource-free-vertex" => [new("texture", 0, "T"), new("sampler", 0, "S"), new("buffer", 0, "Block")],
            _ => throw new ArgumentOutOfRangeException(nameof(variant), variant, "Unknown Metal layout fixture."),
        };

        static void AssertEmittedArguments(GpuShaderStageCode stage, string keyword, EmittedArgument[] expected)
            => Assert.Equal(expected.OrderBy(argument => argument.Name, StringComparer.Ordinal),
                MslEntryPointArguments.ParseBundled(stage, keyword));
    }
}
