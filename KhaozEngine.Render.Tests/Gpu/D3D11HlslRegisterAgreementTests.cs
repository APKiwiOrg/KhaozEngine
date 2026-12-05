using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Checks emitted HLSL registers against the Direct3D 11 layout scheme without a device.</summary>
    public sealed class D3D11HlslRegisterAgreementTests
    {
        [Theory]
        [InlineData("water.surface")]
        [InlineData("water.clipmap")]
        [InlineData("water.triangle")]
        [InlineData("water.clipmap-triangle")]
        public void BundledWaterOpticsAppendsAfterAtmosphereWithoutMovingExistingRegisters(string id)
        {
            var program = GpuShaderBundle.FromAssembly(ShippedShaderBundles.For("KhaozEngine.Render3D")).Get(id);
            const GpuResourceKind t = GpuResourceKind.TextureReadOnly;
            const GpuResourceKind s = GpuResourceKind.Sampler;
            const GpuResourceKind b = GpuResourceKind.UniformBuffer;
            (string Name, GpuResourceKind Kind, int Register)[] expected =
            [
                ("BathyTex", t, 0), ("BathySamp", s, 0), ("OceanMap", t, 1), ("OceanSamp", s, 1),
                ("DepthTex", t, 2), ("Samp", s, 2), ("Water", b, 0), ("Atmosphere", b, 1),
                ("AtmoSkyView", t, 3), ("AtmoSkySampler", s, 3), ("OpticsTex", t, 4), ("OpticsSamp", s, 4),
                ("ColumnShadowAtlas", t, 5), ("ColumnShadowSampler", s, 5), ("WaterLitFrame", b, 2),
                ("ColumnSceneColor", t, 6), ("ColumnColorSampler", s, 6),
            ];
            Assert.Equal(expected.Select((slot, index) => (0, index, slot.Name, slot.Kind, slot.Register)),
                program.Bindings.Select(binding => (binding.Set, binding.Binding, binding.Name, binding.Kind, binding.HlslRegister)));
            var elements = expected.Select((slot, index) => new GpuResourceLayoutElement(slot.Name, slot.Kind,
                index <= 3 || index == 6 ? GpuShaderStages.Vertex | GpuShaderStages.Fragment : GpuShaderStages.Fragment,
                dynamic: index == 6)).ToArray();
            using var layout = new D3D11ResourceLayout(new GpuResourceLayoutDescription(elements));
            D3D11RegisterScheme.RequireBundleRegisters(program, [layout]);

            AssertStageRegisters(program.Vertex.Hlsl, new[] { 0, 1, 2, 3, 6 }.Select(i => expected[i]));
            // Depth, optics and scene colour use texel loads. Their sampler slots remain part of the layout.
            AssertStageRegisters(program.Fragment.Hlsl, expected.Where((_, index) => index is not (5 or 11 or 16)));
            var fragmentSlots = new SpirvStageLayout(program.Fragment.Spirv.Span).ActiveBindings();
            Assert.Equal(new[] { (0u, 12u), (0u, 13u), (0u, 14u), (0u, 15u) },
                fragmentSlots.Where(slot => slot.Set == 0 && slot.Binding >= 12));
            Assert.DoesNotContain(new SpirvStageLayout(program.Vertex.Spirv.Span).ActiveBindings(),
                slot => slot.Set == 0 && slot.Binding >= 12);
        }

        static void AssertStageRegisters(string hlsl, IEnumerable<(string Name, GpuResourceKind Kind, int Index)> expected)
        {
            var slots = expected.Select(binding => (binding.Name, Register:
                new D3D11RegisterSlot(D3D11RegisterScheme.FileFor(binding.Kind), (uint)binding.Index).ToString())).ToArray();
            Assert.Equal(slots.Select(slot => slot.Register).Order(StringComparer.Ordinal),
                RegisterPattern.Matches(hlsl).Select(match => match.Groups[1].Value).Order(StringComparer.Ordinal));
            Assert.All(slots, slot => Assert.Matches($@"\b{Regex.Escape(slot.Name)}(?:_\d+)?\s*:\s*register\({slot.Register}\)", hlsl));
        }

        [Fact]
        public void EveryHistoricalTemporalGraphicsProgram_EmitsTheRegistersTheRegisterSchemeAssigns()
        {
            var problems = new List<string>();
            foreach (ShippedGraphicsProgram program in HistoricalTemporalVisibilityPrograms.GraphicsPrograms())
            {
                CrossCompiledPair pair = SpirvCrossCompile.GlslPairToHlsl(
                    program.VertexGlsl, program.FragmentGlsl, program.Name);
                Compare(program.Name, pair.Reflection, problems, pair.VertexSource, pair.FragmentSource);
            }

            Assert.True(problems.Count == 0, Report(problems));
        }

        [Theory]
        [MemberData(nameof(TemporalVisibilityDxbcRealProgramTests.ActiveFragments), MemberType = typeof(TemporalVisibilityDxbcRealProgramTests))]
        public void BundledTemporalRegistersMatchTheNativeLayoutScheme(string programId, string variant)
        {
            GpuShaderProgram program = TemporalDxbcCapture.Program(programId, variant);
            var layouts = program.Bindings.GroupBy(binding => binding.Set)
                .Select(set => new GpuResourceLayoutDescription(set.Select(binding =>
                    new GpuResourceLayoutElement(binding.Name, binding.Kind, GpuShaderStages.Fragment)).ToArray()));
            var emitted = new[] { program.Vertex.Hlsl, program.Fragment.Hlsl }
                .SelectMany(stage => RegisterPattern.Matches(stage).Select(match => match.Groups[1].Value))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            string? unused = programId switch
            {
                "temporal.prepare" or "temporal.depth-store" or "temporal.depth-visibility-store"
                    or "temporal.detail-update" or "temporalVisibilityProbe.decisionSlow" => "s0",
                "temporal.detail-classify" or "temporal.detail-classify-store" => "t1",
                _ => null,
            };
            Assert.Equal(SchemeRegisters(layouts).Where(register => register != unused), emitted);
        }

        static void Compare(string name, ShaderReflection reflection, List<string> problems, params string[] stages)
        {
            var emitted = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string stage in stages)
                foreach (Match match in RegisterPattern.Matches(stage))
                    emitted.Add(match.Groups[1].Value);

            SortedSet<string> assigned = SchemeRegisters(reflection.ResourceLayouts);
            if (emitted.SetEquals(assigned)) return;

            problems.Add($"  {name}:\n"
                + $"    emitted   {string.Join(" ", emitted)}\n"
                + $"    assigned  {string.Join(" ", assigned)}");
        }

        // Every register the CPU side would bind for this program, through the real numbering function. The
        // layouts arrive in set order and the scheme's per-set base is the running total of the earlier ones,
        // which is the same accumulation a pipeline does over its ResourceLayouts array.
        static SortedSet<string> SchemeRegisters(IEnumerable<GpuResourceLayoutDescription> layouts)
        {
            var registers = new SortedSet<string>(StringComparer.Ordinal);
            var running = new D3D11RegisterCounts(0, 0, 0, 0);
            foreach (GpuResourceLayoutDescription layout in layouts)
            {
                var slots = new D3D11RegisterSlot[layout.Elements.Length];
                D3D11RegisterCounts counts = D3D11RegisterScheme.AssignWithinLayout(layout.Elements, slots);
                foreach (D3D11RegisterSlot slot in slots)
                    registers.Add(D3D11RegisterScheme.Absolute(running, slot).ToString());
                running = running.Plus(counts);
            }

            return registers;
        }

        static string Report(List<string> problems) =>
            "The emitted HLSL names registers the Direct3D 11 register scheme does not assign, or misses ones it "
            + "does. Every shader still compiles and every pixel is wrong, so this is the failure the golden "
            + "suite reports as a black frame on the Windows leg alone. Either HlslRegisterRemap stopped "
            + "installing the numbering, or a SPIRV-Cross upgrade stopped consulting it.\n"
            + string.Join("\n", problems);

        static readonly Regex RegisterPattern =
            new(@"register\(([btsu]\d+)\)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    }
}
