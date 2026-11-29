using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class LitModelPackingTests
{
    [Theory]
    [InlineData("model.rigid", 0, 15, 22)]
    [InlineData("model.skinned", 1, 7, 12)]
    public void CompiledBlocksMatchTheHostPacking(string id, int materialSet, int waterBinding, int materialBinding)
    {
        var program = Bundle().Get(id);
        var fragment = new SpirvPacking(program.Fragment.Spirv.Span);
        var vertex = new SpirvPacking(program.Vertex.Spirv.Span);
        uint header = ModelRenderer.HeaderBytes, array = ModelRenderer.LightArrayBytes;
        uint shadows = ModelRenderer.ShadowTailOffset, pointShadows = ModelRenderer.PointShadowTailOffset;
        uint cluster = ModelRenderer.ClusterTailOffset;
        uint[] frameOffsets =
        [
            FrameOffset(nameof(ModelRenderer.FrameUbo.ViewProj)), FrameOffset(nameof(ModelRenderer.FrameUbo.Dir)),
            FrameOffset(nameof(ModelRenderer.FrameUbo.Color)), FrameOffset(nameof(ModelRenderer.FrameUbo.Ambient)),
            FrameOffset(nameof(ModelRenderer.FrameUbo.Params)), FrameOffset(nameof(ModelRenderer.FrameUbo.FillDir)),
            FrameOffset(nameof(ModelRenderer.FrameUbo.FillColor)), FrameOffset(nameof(ModelRenderer.FrameUbo.CameraPos)),
            header, header + array, shadows, shadows + 256, shadows + 272, shadows + 288,
            ModelRenderer.RenderOriginOffset, pointShadows, pointShadows + array, pointShadows + array + 16,
            ModelRenderer.PointShadowTransientTailOffset, cluster, cluster + 16,
            ModelRenderer.InteriorCutWindowOffset, ModelRenderer.InteriorCutHeightsOffset,
            IndirectUniforms.TailOffset, IndirectUniforms.TailOffset + 16,
        ];
        var frame = fragment.AssertBlock(0, 0, frameOffsets);
        fragment.AssertMatrix(frame[0], 0);
        vertex.AssertMatrix(vertex.AssertBlock(0, 0, frameOffsets)[0], 0);
        fragment.AssertArray(frame, 8, (uint)ModelRenderer.MaxPointLights, 16);
        fragment.AssertArray(frame, 9, (uint)ModelRenderer.MaxPointLights, 16);
        fragment.AssertArray(frame, 10, (uint)ModelRenderer.MaxCascades, 64, matrix: true);
        fragment.AssertArray(frame, 15, (uint)ModelRenderer.MaxPointLights, 16);
        fragment.AssertArray(frame, 24, (ModelRenderer.UboBytes - frameOffsets[^1]) / 16, 16);

        fragment.AssertBlock(materialSet, materialBinding, (uint)Marshal.OffsetOf<ModelRenderer.MaterialParamsUbo>(
            nameof(ModelRenderer.MaterialParamsUbo.Emissive)));
        fragment.AssertStorage(0, waterBinding, 16);

        if (materialSet == 1)
        {
            var draw = vertex.AssertBlock(0, 3, 0, ModelRenderer.SkinnedHeaderBytes / 2);
            vertex.AssertMatrix(draw[0], 0);
            vertex.AssertMatrix(draw[0], 1);
            var palette = vertex.AssertBlock(2, 0, 0);
            vertex.AssertArray(palette, 0, SkinningMath.MaxBonesPerDraw,
                SkinnedBonePalette.SlotBytes / SkinningMath.MaxBonesPerDraw, matrix: true);
        }
    }

    [Fact]
    public void CompiledPreviousPaletteHasOneModelMatrixBeforeTheBones()
    {
        var vertex = new SpirvPacking(Bundle().Get("litPacking.readback").Vertex.Spirv.Span);
        uint boneBytes = SkinnedBonePalette.SlotBytes;
        var previous = vertex.AssertBlock(1, 1, 0, SkinnedMotionPalette.PayloadBytes - boneBytes);
        vertex.AssertMatrix(previous[0], 0);
        vertex.AssertArray(previous, 1, SkinningMath.MaxBonesPerDraw,
            boneBytes / SkinningMath.MaxBonesPerDraw, matrix: true);
    }

    static uint FrameOffset(string member) => (uint)Marshal.OffsetOf<ModelRenderer.FrameUbo>(member);

    internal sealed class SpirvPacking
    {
        const uint TypeArray = 28, TypeRuntimeArray = 29, TypeStruct = 30, TypePointer = 32;
        const uint Constant = 43, Variable = 59, Decorate = 71, MemberDecorate = 72;
        const uint RowMajor = 4, ArrayStride = 6, MatrixStride = 7, Binding = 33, Set = 34, Offset = 35;
        readonly List<(uint Opcode, uint[] Operands)> _instructions = [];

        internal SpirvPacking(ReadOnlySpan<byte> code)
        {
            var reader = new SpirvLocalSize.Instructions(code, nameof(LitModelPackingTests));
            while (reader.MoveNext())
                _instructions.Add((reader.Opcode, reader.Current[1..].ToArray()));
        }

        internal uint[] AssertBlock(int set, int binding, params uint[] offsets)
        {
            uint[] block = Block(set, binding);
            AssertOffsets(block, offsets);
            return block;
        }

        internal void AssertStorage(int set, int binding, uint stride, params uint[] elementOffsets)
        {
            uint[] block = Block(set, binding);
            AssertOffsets(block, [0]);
            var array = Of(TypeRuntimeArray).Single(type => type[0] == block[1]);
            Assert.Equal(stride, Decoration(array[0], ArrayStride));
            if (elementOffsets.Length != 0)
                AssertOffsets(Of(TypeStruct).Single(type => type[0] == array[1]), elementOffsets);
        }

        internal void AssertArray(uint[] block, uint member, uint count, uint stride, bool matrix = false)
        {
            uint id = block[member + 1];
            if (Of(TypeStruct).SingleOrDefault(type => type[0] == id) is { } wrapper)
            {
                AssertOffsets(wrapper, [0]);
                block = wrapper;
                member = 0;
                id = wrapper[1];
            }
            if (matrix)
                AssertMatrix(block[0], member);
            var array = Of(TypeArray).Single(type => type[0] == id);
            Assert.Equal(count, Of(Constant).Single(constant => constant[1] == array[2])[2]);
            Assert.Equal(stride, Decoration(id, ArrayStride));
        }

        internal void AssertMatrix(uint block, uint member)
        {
            var decorations = Of(MemberDecorate).Where(words => words[0] == block && words[1] == member).ToArray();
            Assert.Contains(decorations, words => words[2] == RowMajor);
            Assert.Equal(16u, decorations.Single(words => words[2] == MatrixStride)[3]);
        }

        uint[] Block(int set, int binding)
        {
            var variable = Of(Variable).Single(words => Decoration(words[1], Set) == set
                && Decoration(words[1], Binding) == binding);
            uint pointee = Of(TypePointer).Single(words => words[0] == variable[0])[2];
            return Of(TypeStruct).Single(words => words[0] == pointee);
        }

        void AssertOffsets(uint[] structure, uint[] expected)
            => Assert.Equal(expected, Enumerable.Range(0, structure.Length - 1).Select(member =>
                Of(MemberDecorate).Single(words => words[0] == structure[0] && words[1] == member && words[2] == Offset)[3]));

        uint? Decoration(uint id, uint kind)
            => Of(Decorate).SingleOrDefault(words => words[0] == id && words[1] == kind)?[2];

        IEnumerable<uint[]> Of(uint opcode) => _instructions.Where(item => item.Opcode == opcode).Select(item => item.Operands);
    }
}
