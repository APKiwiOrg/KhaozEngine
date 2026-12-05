using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>GLSL resource layout and emitted Metal argument checks, including legacy water regressions.</summary>
    public sealed class MslBindingOrderGuardTests
    {
        // ---- 1. The graphics pair, which had no guard at all before 17.36.0 -------------------------------

        /// <summary>
        /// THE FFT OCEAN'S OWN REGRESSION, INVERTED BY ROW 10 (issue #323, and the "One map array, bound first"
        /// section of the FFT ocean design). The water fragment reads the ocean map (binding 2) and then the
        /// resolved scene depth (binding 4). Lifting the scene-depth read above the cascade block used to swap
        /// the two on Metal, because the cross-compiler numbered a stage's textures by FIRST REFERENCE while the
        /// resource layout was counted in binding order, and the shipped symptom was the water reading its own
        /// derivative layer as the scene depth: it rendered, it just rendered wrong, on Metal only.
        /// <para>
        /// SINCE 18.0.0 THE INDEX IS AUTHORED IN BINDING ORDER, so moving a read moves nothing. The perturbation
        /// is still applied and still proved to change the source, because the value of this row now is that it
        /// says WHICH edit stopped mattering and why.
        /// </para>
        /// </summary>
        [Fact]
        public void LegacyGlsl_TheWaterFragmentWithItsSceneDepthReadLifted_IsAcceptedBecauseTheIndexIsAuthored()
        {
            const string depthRead = "    ivec2 sz = textureSize(sampler2D(DepthTex, Samp), 0);\n";
            const string oceanBlock = "    vec2 oceanSlope = vec2(0.0);\n";

            string lf = FrozenWaterShaders.SurfaceFragment.Replace("\r\n", "\n");
            Assert.Contains(depthRead, lf);
            Assert.Contains(oceanBlock, lf);

            foreach (string source in new[] { lf, lf.Replace("\n", "\r\n") })
            {
                string nl = NewlineOf(source);
                string broken = source
                    .Replace(depthRead.Replace("\n", nl), "")
                    .Replace(oceanBlock.Replace("\n", nl), depthRead.Replace("\n", nl) + oceanBlock.Replace("\n", nl));
                Assert.NotEqual(source, broken);

                ShaderValidation.ValidatePair(
                    FrozenWaterShaders.SurfaceVertex, broken, "WaterWithTheDepthReadLifted");
                ShaderValidation.ValidatePair(FrozenWaterShaders.SurfaceVertex, source, "WaterUnmodified");
            }
        }

        /// <summary>
        /// THE PREFIX PROPERTY, RETIRED BY #604. Drop the water VERTEX's bathymetry tap (binding 0) and the vertex
        /// is left reading the ocean map (binding 2) while the fragment still reads both, so the vertex's textures
        /// are no longer a prefix of the layout's. That was a refusal until #604: the retired Veldrid
        /// Metal backend bound the ocean map at texture index 1 for every stage, the vertex's emission numbered
        /// its one texture 0, and no binding number reconciled the two.
        /// <para>
        /// NOTHING COUNTS OVER THE WHOLE LAYOUT ANY MORE. The index each element gets is authored from the
        /// reflected layout and the native Metal backend binds against the same scheme, so an element a stage does
        /// not read simply leaves a gap in that stage's indices and shifts nothing. The perturbed source is
        /// ACCEPTED, and this row is where that shows.
        /// </para>
        /// <para>
        /// The perturbation is one expression replaced by the fallback constant already sitting beside it, which
        /// is what a plausible "the depth field is off in the vertex" edit would look like.
        /// </para>
        /// </summary>
        [Fact]
        public void LegacyGlsl_TheWaterVertexThatStopsReadingTheBathymetry_IsAcceptedBecauseThePrefixCheckRetired()
        {
            const string tap = "textureLod(sampler2D(BathyTex, BathySamp), buv, 0.0).r : KE_BATHY_DEEP;";
            const string dropped = "KE_BATHY_DEEP : KE_BATHY_DEEP;";

            string lf = FrozenWaterShaders.SurfaceVertex.Replace("\r\n", "\n");
            Assert.Contains(tap, lf);

            string broken = lf.Replace(tap, dropped);
            Assert.NotEqual(lf, broken);

            ShaderValidation.ValidatePair(broken, FrozenWaterShaders.SurfaceFragment, "WaterWithoutTheVertexBathyTap");
            ShaderValidation.ValidatePair(lf, FrozenWaterShaders.SurfaceFragment, "WaterUnmodified");
        }

        /// <summary>
        /// AN ATTRIBUTED ENTRY POINT IS STILL READ. SPIRV-Cross emits a function attribute on the SAME LINE as
        /// the entry point it decorates, so a fragment declaring <c>layout(early_fragment_tests) in;</c> comes
        /// out as <c>[[ early_fragment_tests ]] fragment main0_out main0(...)</c>. A parse that accepts the stage
        /// keyword only at the start of a line loses that entry point, and since an entry point the parse cannot
        /// find is SILENCE rather than a throw, such a shader would validate clean with no checks at all.
        /// <para>
        /// THE PROOF IS THE RESOLVED ARGUMENT TABLE ITSELF, and it had to move twice. It was a reversed reference
        /// order until row 10 made that legal, then a prefix violation until #604 retired that check, and with no
        /// refusal left to provoke, an indirect proof has nothing to stand on: a green
        /// <c>ValidatePair</c> is now exactly what a guard seeing NOTHING would also produce. So this asks
        /// <c>CheckStage</c> directly and reads what it resolved. Non-null separates "found the entry point" from
        /// "returned null and said nothing", and the resolved <c>(set, binding)</c> pairs separate "found it" from
        /// "found something empty".
        /// </para>
        /// <para>
        /// The emission is asserted to actually carry the attribute ahead of the keyword on the same line, because
        /// otherwise this row would pass just as happily on a plain entry point and would be pinning nothing.
        /// </para>
        /// </summary>
        [Fact]
        public void AFragmentDeclaringEarlyFragmentTestsIsStillFoundByTheParse()
        {
            const string tag = "EarlyFragmentTests";
            const string frag = @"#version 450
layout(early_fragment_tests) in;
layout(set=0, binding=0) uniform texture2D A;
layout(set=0, binding=1) uniform sampler S;
layout(location=0) out vec4 o;
void main() { o = texture(sampler2D(A, S), vec2(0.5)); }";

            byte[] vertSpirv = SpirvFrontEnd.ToSpirv(PositionOnlyVert, GpuShaderStages.Vertex, tag);
            byte[] fragSpirv = SpirvFrontEnd.ToSpirv(frag, GpuShaderStages.Fragment, tag);
            CrossCompiledPair msl = SpirvCrossCompile.VertexFragmentToMsl(vertSpirv, fragSpirv, tag);

            // The attribute really is on the entry point's own line, which is the whole reason BeginsADeclaration
            // accepts a closing bracket as a place a declaration may start.
            int at = msl.FragmentSource.IndexOf("fragment ", System.StringComparison.Ordinal);
            Assert.True(at > 0, "the emitted fragment source declares no fragment entry point at all");
            string beforeOnThatLine = msl.FragmentSource[(msl.FragmentSource.LastIndexOf('\n', at) + 1)..at].TrimEnd();
            Assert.EndsWith("]]", beforeOnThatLine);

            var bySpace = MslBindingOrder.CheckStage(fragSpirv, msl.FragmentSource, MslBindingOrder.Fragment, tag);
            Assert.NotNull(bySpace);
            Assert.Equal(new[] { (0u, 0u) }, Declared(bySpace!, "texture"));
            Assert.Equal(new[] { (0u, 1u) }, Declared(bySpace!, "sampler"));
        }

        static (uint Set, uint Binding)[] Declared(
            Dictionary<string, List<MslBoundResource>> bySpace, string space)
        {
            var declared = new List<(uint, uint)>();
            foreach (MslBoundResource r in bySpace[space]) declared.Add((r.Set, r.Binding));
            declared.Sort(static (a, b) => a.Item1 != b.Item1 ? a.Item1.CompareTo(b.Item1) : a.Item2.CompareTo(b.Item2));
            return declared.ToArray();
        }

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
        {
            var entry = Regex.Match(stage.Msl,
                $@"(?m)^[ \t]*(?:\[\[\s*{keyword}\s*\]\]|{keyword})\s+\w+\s+{Regex.Escape(stage.EntryPoint)}\s*\(");
            Assert.True(entry.Success);
            var emitted = MslEntryPointArguments.Parse(stage.Msl, entry.Value)
                .Select(argument => argument with { Name = Regex.Replace(argument.Name, @"_\d+$", "") });
            Assert.Equal(expected.OrderBy(argument => argument.Name, StringComparer.Ordinal),
                emitted.OrderBy(argument => argument.Name, StringComparer.Ordinal));
        }

        /// <summary>
        /// AN ARRAY OF TEXTURES never reaches the guard: the Metal cross-compile refuses it outright, so the
        /// emission the guard would have parsed does not exist. Pinned here because "the argument type is
        /// <c>array&lt;texture2d&lt;float&gt;, 4&gt;</c>" is otherwise a live false-positive risk in the argument
        /// parse, and this is the fact that says it cannot arise.
        /// </summary>
        [Fact]
        public void AnArrayOfTexturesIsRefusedByTheCrossCompilerRatherThanByTheGuard()
        {
            const string frag = @"#version 450
layout(set=0, binding=0) uniform texture2D T[3];
layout(set=0, binding=1) uniform sampler S;
layout(location=0) out vec4 o;
void main() { o = texture(sampler2D(T[1], S), vec2(0.5)) + texture(sampler2D(T[0], S), vec2(0.5)); }";

            byte[] vertex = SpirvFrontEnd.ToSpirv(PositionOnlyVert, GpuShaderStages.Vertex, "TextureArray");
            byte[] fragment = SpirvFrontEnd.ToSpirv(frag, GpuShaderStages.Fragment, "TextureArray");
            Assert.Throws<ShaderValidationException>(
                () => SpirvCrossCompile.VertexFragmentToMsl(vertex, fragment, "TextureArray"));
            var ex = Assert.Throws<ShaderValidationException>(
                () => ShaderValidation.ValidatePair(PositionOnlyVert, frag, "TextureArray"));
            Assert.DoesNotContain("binding order", ex.Message);
        }

        const string PositionOnlyVert = @"#version 450
layout(location=0) in vec3 P;
void main() { gl_Position = vec4(P, 1.0); }";

        static string NewlineOf(string source) => source.Contains("\r\n") ? "\r\n" : "\n";
    }
}
