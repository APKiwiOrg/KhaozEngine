using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// DECISION M-T3, AS AN ASSERTION RATHER THAN A DETECTOR, over every shipped program, device-free, on every
    /// <c>dotnet test</c>, taken before the first golden run. Section 2.2b of
    /// <c>docs/design/METAL-NATIVE-BACKEND-DESIGN-2026-08-09.md</c> is the ruling this guards.
    ///
    /// <para>
    /// WHAT SEPARATES THIS FROM <see cref="MetalMslAuthoredIndexTests"/>, which asserts the same properties. That
    /// one RE-IMPLEMENTS the join inside the test, because it was measuring whether a mechanism could exist. This
    /// one drives the SHIPPED mechanism, <c>MetalShaderBuild</c> and <c>MetalShaderIndexTable</c>, over the same
    /// corpus. A test that re-implements what it checks passes forever while the shipped path rots beside it,
    /// which is the failure phase 2's byte-equality header records in its own words. Both are kept: the spike is
    /// the ruling's evidence and this is the ruling's guard.
    /// </para>
    /// <para>
    /// THE FAILURE THIS CATCHES IS "EVERYTHING COMPILES AND EVERY PIXEL IS WRONG", which is what
    /// <c>ShaderValidation.CheckMslBufferSlots</c> and the Vulkan binding-table test both exist for, arriving
    /// through the one door Metal leaves open. Three recorded production incidents (7.25.0's model pass reading
    /// the normal texture through the albedo sampler, 7.51.2's crease term reading depth data, and the splat
    /// terrain reading the frame UBO's bytes through the params UBO) are the shape, and every one of them was a
    /// silent wrong render rather than an error.
    /// </para>
    /// <para>
    /// FOUR OF THE FIVE ASSERTIONS ARE ENFORCED BY THE MECHANISM ITSELF, so this exercises them by running it: a
    /// name that is not <c>_&lt;id&gt;</c>, an id with no decorations in that stage's module, a
    /// <c>(set, binding)</c> outside the declared array, a kind that does not match its index space, and two
    /// arguments resolving to one element all THROW inside <c>MetalShaderIndexTable.Build</c>. The refusals are
    /// driven directly in <see cref="MetalShaderIndexTableRefusalTests"/>. What this file adds on top is the
    /// census, so an emptied catalog cannot satisfy the assertions by having nothing to check, and the sixth
    /// assertion below, which no mechanism enforces.
    /// </para>
    /// <para>
    /// THE SIXTH ASSERTION IS THE INCUMBENT COMPARISON, and 2.2b keeps it through the rollout window on purpose.
    /// Over the shipped set the table and <c>MTLResourceLayout</c>'s per-kind declaration-order arithmetic agree
    /// on every argument, so "this backend changes no binding" is a checked fact rather than a claim, and the
    /// golden family sees exactly one variable move on the day the backend lands. It is the one assertion a
    /// legitimate future divergence retires, and retiring it is a deliberate act with a recorded reason rather
    /// than a number to update.
    /// </para>
    /// </summary>
    public sealed class MetalShaderIndexTableTests
    {
        [Theory]
        [MemberData(nameof(ShippedShaderBundles.ComputeCases), MemberType = typeof(ShippedShaderBundles))]
        public void Every_bundled_compute_variant_has_its_exact_metal_table(string assembly, string id, string variant)
        {
            var program = GpuShaderBundle.FromAssembly(ShippedShaderBundles.For(assembly)).GetCompute(id, variant);
            var built = MetalBundledProgram.Msl(program);
            (GpuResourceKind Kind, MetalIndexSpace Space, int Index)[] slots = id switch
            {
                "ocean.row" =>
                [
                    (GpuResourceKind.UniformBuffer, MetalIndexSpace.Buffer, 0),
                    (GpuResourceKind.StructuredBufferReadWrite, MetalIndexSpace.Buffer, 1),
                    (GpuResourceKind.StructuredBufferReadWrite, MetalIndexSpace.Buffer, 2),
                ],
                "ocean.column" =>
                [
                    (GpuResourceKind.UniformBuffer, MetalIndexSpace.Buffer, 0),
                    (GpuResourceKind.StructuredBufferReadWrite, MetalIndexSpace.Buffer, 1),
                    (GpuResourceKind.StructuredBufferReadWrite, MetalIndexSpace.Buffer, 2),
                    (GpuResourceKind.TextureReadWrite, MetalIndexSpace.Texture, 0),
                ],
                "coverage.carry-skin" or "coverage.carry-basis" or "coverage.carry-gather" => CarrySlots(),
                "coverage.carry-transport" =>
                    [.. CarrySlots(), (GpuResourceKind.StructuredBufferReadOnly, MetalIndexSpace.Buffer, 4)],
                "coverage.carry-publish" =>
                    [.. CarrySlots(), (GpuResourceKind.StructuredBufferReadWrite, MetalIndexSpace.Buffer, 4)],
                _ => throw new ArgumentOutOfRangeException(nameof(id), id, "No expected Metal binding table is defined."),
            };

            var expected = slots.Select((slot, binding) => new KeyValuePair<MetalIndexTableKey, MetalIndexTableEntry>(
                new(0, binding, MetalShaderStage.Compute), new(slot.Space, slot.Index))).ToArray();
            var actual = built.Table.Entries().ToArray();
            Assert.Equal(expected, actual);

            Assert.Equal(slots.Select(slot => (slot.Kind, GpuShaderStages.Compute)),
                Assert.Single(built.Table.Layouts).Elements.Select(element => (element.Kind, element.Stages)));
            var perKind = IncumbentIndices(built.Table.Layouts);
            foreach (var (key, entry) in actual)
            {
                var (buffer, texture, sampler) = perKind[(key.Set, key.Binding)];
                int index = entry.Space switch
                {
                    MetalIndexSpace.Buffer => buffer,
                    MetalIndexSpace.Texture => texture,
                    _ => sampler,
                };
                Assert.Equal(index, entry.Index);
            }

            var stage = Assert.Single(built.Stages);
            Assert.Equal(MetalShaderStage.Compute, stage.Stage);
            // Carry uses a shared layout with slots that individual entries leave unused.
            if (!id.StartsWith("coverage.carry-", StringComparison.Ordinal))
                Assert.Equal(ResourceAttributes(stage.Msl), actual.Length);
        }

        static (GpuResourceKind Kind, MetalIndexSpace Space, int Index)[] CarrySlots() =>
        [
            (GpuResourceKind.StructuredBufferReadOnly, MetalIndexSpace.Buffer, 0),
            (GpuResourceKind.StructuredBufferReadOnly, MetalIndexSpace.Buffer, 1),
            (GpuResourceKind.StructuredBufferReadWrite, MetalIndexSpace.Buffer, 2),
            (GpuResourceKind.StructuredBufferReadWrite, MetalIndexSpace.Buffer, 3),
        ];

        static int ResourceAttributes(string msl)
            => Regex.Matches(msl, @"\[\[\s*(?:buffer|texture|sampler)\s*\(").Count;

        /// <summary>
        /// <c>MTLResourceLayout</c>'s and <c>GetBufferBase</c>'s arithmetic, reproduced here as the STANDING
        /// GUARD, over the engine's own mirror types. It is reproduced a second time in
        /// <see cref="MetalMslAuthoredIndexTests"/>, over Veldrid's types, as the ruling's EVIDENCE, and both
        /// copies are deliberate: the spike measures the incumbent as the incumbent actually spells it, and this
        /// one keeps that comparison running against the shipped mechanism. What 2.2b requires is the part both
        /// of them keep, which is that the per-kind arithmetic is written as the COMPARISON and never as the
        /// binding path. Per-kind counters, with uniform and both structured kinds sharing a buffer counter and
        /// both texture kinds sharing a texture counter, accumulated across the preceding layouts in declaration
        /// order.
        ///
        /// <para>TWO COPIES IS THE LIMIT, WHICH IS WHY THIS ONE IS <c>internal</c>. MM6's mechanism row,
        /// <c>MetalTwoUniformBufferGpuTests.TheSplitStageProgramNowAgreesWithTheCount_BecauseTheIndexIsAuthored</c>, needs
        /// the same walk to say where the incumbent WOULD have put the buffer, and it reads this one rather than
        /// writing a third. So a correction to the arithmetic lands in both places at once, and the only other
        /// copy left is the spike's, which is deliberately over Veldrid's own types.</para>
        /// </summary>
        internal static Dictionary<(int Set, int Binding), (int Buffer, int Texture, int Sampler)> IncumbentIndices(
            IReadOnlyList<GpuResourceLayoutDescription> layouts)
        {
            var indices = new Dictionary<(int, int), (int, int, int)>();
            int buffers = 0, textures = 0, samplers = 0;

            for (int set = 0; set < layouts.Count; set++)
            {
                GpuResourceLayoutElement[] elements = layouts[set].Elements;
                for (int e = 0; e < elements.Length; e++)
                {
                    indices[(set, e)] = (buffers, textures, samplers);
                    switch (MetalIndexSpaces.For(elements[e].Kind))
                    {
                        case MetalIndexSpace.Buffer: buffers++; break;
                        case MetalIndexSpace.Texture: textures++; break;
                        default: samplers++; break;
                    }
                }
            }

            return indices;
        }
    }
}
