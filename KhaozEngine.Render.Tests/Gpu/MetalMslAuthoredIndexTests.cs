using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Checks Metal resource slots against emitted MSL for legacy and bundled programs.</summary>
    public sealed class MetalMslAuthoredIndexTests
    {
        static readonly Lazy<IReadOnlyDictionary<string, GpuShaderBundle>> ShippedBundles = new(() =>
            ShippedShaderBundles.Names.ToDictionary(name => name,
                name => GpuShaderBundle.FromAssembly(ShippedShaderBundles.For(name)), StringComparer.Ordinal));

        public static IEnumerable<object[]> BundledGraphicsCases()
            => ShippedBundles.Value.SelectMany(item => item.Value.Programs.Select(program =>
                new object[] { item.Key, program.Id, program.Variant }));

        [Fact]
        public void BundledGraphicsCasesMatchTheRecordedGraphicsRoster()
        {
            var expected = ShaderBundleHashTests.RecordedGraphicsKeys().Order().ToArray();
            Assert.NotEmpty(expected);
            var actual = BundledGraphicsCases().Select(row =>
            {
                string id = (string)row[1];
                string variant = (string)row[2];
                return (Assembly: (string)row[0], Key: variant.Length == 0 ? id : $"{id}:{variant}");
            }).Order();
            Assert.Equal(expected, actual);
        }

        [Theory]
        [MemberData(nameof(BundledGraphicsCases))]
        public void EveryBundledGraphicsArgumentMatchesItsAuthoredTableEntry(string assembly, string id, string variant)
        {
            var program = ShippedBundles.Value[assembly].Get(id, variant);
            var table = MetalBundledProgram.Msl(program).Table;
            string label = $"{assembly}/{id}/{variant}";
            CheckBundledStage(label, program, table, program.Vertex, MetalShaderStage.Vertex, "vertex");
            CheckBundledStage(label, program, table, program.Fragment, MetalShaderStage.Fragment, "fragment");
        }

        [Fact]
        public void ABundleCanOmitVertexArgumentsWithoutDroppingTheirFragmentSlots()
        {
            var program = MetalBindProgram.BundledProgram();
            var table = MetalBundledProgram.Msl(program).Table;

            Assert.Equal([new EmittedArgument("buffer", 0, "Frame")],
                CheckBundledStage(program.Id, program, table, program.Vertex, MetalShaderStage.Vertex, "vertex"));
            Assert.Equal(
                [
                    new EmittedArgument("texture", 0, "Albedo"),
                    new EmittedArgument("buffer", 0, "Frame"),
                    new EmittedArgument("buffer", 1, "Material"),
                    new EmittedArgument("sampler", 0, "Samp"),
                ],
                CheckBundledStage(program.Id, program, table, program.Fragment, MetalShaderStage.Fragment, "fragment"));
            Assert.True(table.TryGetIndex(0, MetalBindProgram.MaterialBinding, MetalShaderStage.Vertex, out _));
            Assert.True(table.TryGetIndex(0, MetalBindProgram.TextureBinding, MetalShaderStage.Vertex, out _));
            Assert.True(table.TryGetIndex(0, MetalBindProgram.SamplerBinding, MetalShaderStage.Vertex, out _));
        }

        static EmittedArgument[] CheckBundledStage(string label, GpuShaderProgram program,
            MetalShaderIndexTable table, GpuShaderStageCode code, MetalShaderStage stage, string keyword)
        {
            var arguments = MslEntryPointArguments.ParseBundled(code, keyword);
            var seen = new HashSet<(int Set, int Binding)>();
            foreach (EmittedArgument argument in arguments)
            {
                string where = $"{label} {stage}: {argument.Name} [[{argument.Space}({argument.Index})]]";
                var binding = Assert.Single(program.Bindings, b => b.Name == argument.Name);
                Assert.True(seen.Add((binding.Set, binding.Binding)), where);
                Assert.True(table.TryGetIndex(binding.Set, binding.Binding, stage, out MetalIndexTableEntry slot), where);
                Assert.Equal((slot.Space.Word(), slot.Index), (argument.Space, argument.Index));
            }

            return arguments;
        }

    }
}
