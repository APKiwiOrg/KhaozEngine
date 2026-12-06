using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Metal layout compatibility and canonical cache identity.</summary>
    public sealed class MetalShaderIndexTableRefusalTests
    {
        [Fact]
        public void ADeclaredLayoutArrayOfADifferentShape_IsRefusedByTheShapeCheck()
        {
            MetalShaderIndexTable table = MetalShaderIndexTable.FromEntries(
                [
                    new("frame", 0, 0, GpuResourceKind.UniformBuffer, 0, 0),
                    new("surface", 0, 1, GpuResourceKind.TextureReadOnly, 0, 0),
                ], "shape");

            table.RequireLayoutShape(Layout(GpuResourceKind.UniformBuffer, GpuResourceKind.TextureReadOnly), "ok");

            var count = Assert.Throws<ShaderValidationException>(() => table.RequireLayoutShape(new[]
            {
                new GpuResourceLayoutDescription(Elements(GpuResourceKind.UniformBuffer)),
                new GpuResourceLayoutDescription(Elements(GpuResourceKind.Sampler)),
            }, "two sets"));
            Assert.Equal(ShaderValidationRefusal.MetalLayoutCountMismatch, count.Reason);
            Assert.Equal("two sets", count.Label);
            Assert.Equal(2, count.DeclaredLayoutCount);
            Assert.Equal(1, count.ReflectedLayoutCount);
            var elements = Assert.Throws<ShaderValidationException>(() => table.RequireLayoutShape(Layout(GpuResourceKind.UniformBuffer), "one element"));
            Assert.Equal(ShaderValidationRefusal.MetalLayoutElementCountMismatch, elements.Reason);
            Assert.Equal("one element", elements.Label);
            Assert.Equal(0, elements.Set);
            Assert.Equal(1, elements.DeclaredElementCount);
            Assert.Equal(2, elements.ReflectedElementCount);
            var kind = Assert.Throws<ShaderValidationException>(() => table.RequireLayoutShape(
                Layout(GpuResourceKind.UniformBuffer, GpuResourceKind.Sampler), "wrong kind"));
            Assert.Equal(ShaderValidationRefusal.MetalLayoutKindMismatch, kind.Reason);
            Assert.Equal("wrong kind", kind.Label);
            Assert.Equal(0, kind.Set);
            Assert.Equal(1, kind.Binding);
            Assert.Equal(GpuResourceKind.Sampler, kind.DeclaredKind);
            Assert.Equal(GpuResourceKind.TextureReadOnly, kind.ReflectedKind);
        }

        /// <summary>
        /// ROW 10'S SEAT, PINNED: <c>ContentKey</c> is a COMPLETE identity of the table, layouts included. Two
        /// programs with the same entries and different layouts must not dedup onto one instance, because pin 4
        /// compares a pipeline's declared array against the table's layouts, so a shared table would answer
        /// pipeline B's own correct array with program A's reflection and refuse it.
        /// </summary>
        [Fact]
        public void TwoTablesWithTheSameEntriesAndDifferentLayouts_DoNotShareAContentKey()
        {
            // The two layouts disagree only at element 1, which NEITHER stage references, so both tables carry
            // the same single entry. That is the ordinary shape rather than a contrived one: over the shipped set
            // 95 of 254 stage/element slots are unreferenced by their stage.
            MetalShaderIndexTable withTexture = OneEntry(
                GpuResourceKind.UniformBuffer, GpuResourceKind.TextureReadOnly);
            MetalShaderIndexTable withSampler = OneEntry(
                GpuResourceKind.UniformBuffer, GpuResourceKind.Sampler);

            Assert.Equal(1, withTexture.Count);
            Assert.Equal(withTexture.Count, withSampler.Count);
            Assert.True(withTexture.TryGetIndex(0, 0, MetalShaderStage.Fragment, out MetalIndexTableEntry mine));
            Assert.True(withSampler.TryGetIndex(0, 0, MetalShaderStage.Fragment, out MetalIndexTableEntry theirs));
            Assert.Equal(mine, theirs);

            Assert.NotEqual(withTexture.ContentKey, withSampler.ContentKey);

            // POSITIVE CONTROL, so the row above is not passing because every table gets its own key: the same
            // content really does render the same string, which is the whole point of the seam.
            Assert.Equal(
                withTexture.ContentKey,
                OneEntry(GpuResourceKind.UniformBuffer, GpuResourceKind.TextureReadOnly).ContentKey);
        }

        /// <summary>A table over the given layout whose fragment stage references element 0 and nothing else. The
        /// first kind has to be a buffer kind, because the assertions above read a buffer index.</summary>
        static MetalShaderIndexTable OneEntry(params GpuResourceKind[] kinds)
            => MetalBindProgram.BufferTable(Layout(kinds), (0, 0, MetalShaderStage.Fragment, 0));

        static GpuResourceLayoutDescription[] Layout(params GpuResourceKind[] kinds)
            => new[] { new GpuResourceLayoutDescription(Elements(kinds)) };

        static GpuResourceLayoutElement[] Elements(params GpuResourceKind[] kinds)
        {
            var elements = new GpuResourceLayoutElement[kinds.Length];
            for (int i = 0; i < kinds.Length; i++)
                elements[i] = new GpuResourceLayoutElement("e" + i, kinds[i], GpuShaderStages.Fragment);
            return elements;
        }
    }
}
