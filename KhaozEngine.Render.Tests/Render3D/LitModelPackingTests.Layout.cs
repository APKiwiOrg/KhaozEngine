using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;
using FoliageUniforms = KhaozEngine.Render3D.Rendering.ModelRenderer.FoliageUniforms;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class LitModelPackingTests
{
    [Theory]
    [InlineData("model.rigid", 0, 15, 22)]
    [InlineData("model.skinned", 1, 7, 12)]
    [InlineData("foliage.lit", 0, 15, 22)]
    [InlineData("foliage.lit-motion", 0, 15, 22)]
    [InlineData("foliage.opaque", 0, 10, -1)]
    [InlineData("foliage.opaque-motion", 0, 10, -1)]
    [InlineData("ground.splat", 1, 6, -1)]
    [InlineData("ground.tile", 1, 6, -1)]
    [InlineData("ground.splat-motion", 1, 6, -1)]
    [InlineData("ground.tile-motion", 1, 6, -1)]
    [InlineData("ground.relief", 1, 6, -1)]
    [InlineData("ground.relief-hex", 1, 6, -1)]
    [InlineData("ground.relief-motion", 1, 6, -1)]
    [InlineData("ground.relief-hex-motion", 1, 6, -1)]
    public void CompiledBlocksMatchTheHostPacking(string id, int materialSet, int waterBinding, int materialBinding)
    {
        var program = Render3DShaderBundle.Get(id);
        var fragment = new SpirvPacking(program.Fragment.Spirv.Span);
        var vertex = new SpirvPacking(program.Vertex.Spirv.Span);
        uint header = ModelRenderer.HeaderBytes, array = ModelRenderer.LightArrayBytes;
        uint pointShadows = ModelRenderer.PointShadowTailOffset;
        uint cluster = ModelRenderer.ClusterTailOffset;
        (string Name, uint Offset)[] frameMembers =
        [
            ("ViewProj", FrameOffset(nameof(ModelRenderer.FrameUbo.ViewProj))),
            ("LightDir", FrameOffset(nameof(ModelRenderer.FrameUbo.Dir))),
            ("LightColor", FrameOffset(nameof(ModelRenderer.FrameUbo.Color))),
            ("Ambient", FrameOffset(nameof(ModelRenderer.FrameUbo.Ambient))),
            ("Params", FrameOffset(nameof(ModelRenderer.FrameUbo.Params))),
            ("FillDir", FrameOffset(nameof(ModelRenderer.FrameUbo.FillDir))),
            ("FillColor", FrameOffset(nameof(ModelRenderer.FrameUbo.FillColor))),
            ("CameraPos", FrameOffset(nameof(ModelRenderer.FrameUbo.CameraPos))),
            ("PointPosRadius", header),
            ("PointColorIntensity", header + array),
            ("ShadowMat", ShadowOffset(nameof(ModelRenderer.ShadowUbo.Cascade0))),
            ("ShadowParams", ShadowOffset(nameof(ModelRenderer.ShadowUbo.Params))),
            ("ShadowParams2", ShadowOffset(nameof(ModelRenderer.ShadowUbo.Params2))),
            ("ShadowNormalOffsets", ShadowOffset(nameof(ModelRenderer.ShadowUbo.NormalOffsets))),
            ("RenderOrigin", ModelRenderer.RenderOriginOffset),
            ("PointShadowParams", pointShadows),
            ("PointShadowAtlas", pointShadows + array),
            ("PointShadowFilter", pointShadows + array + 16),
            ("PointShadowTransientAtlas", ModelRenderer.PointShadowTransientTailOffset),
            ("ClusterDepth", cluster),
            ("ClusterCamera", cluster + 16),
            ("InteriorCutWindow", ModelRenderer.InteriorCutWindowOffset),
            ("InteriorCutHeights", ModelRenderer.InteriorCutHeightsOffset),
            ("IndirectParams", IndirectUniforms.TailOffset),
            ("IrradianceSH", IndirectUniforms.TailOffset + 16),
        ];
        var frame = fragment.AssertNamedBlock(0, 0, frameMembers);
        fragment.AssertMatrix(frame[0], 0);
        vertex.AssertMatrix(vertex.AssertNamedBlock(0, 0, frameMembers)[0], 0);
        fragment.AssertArray(frame, 8, (uint)ModelRenderer.MaxPointLights, 16);
        fragment.AssertArray(frame, 9, (uint)ModelRenderer.MaxPointLights, 16);
        fragment.AssertArray(frame, 10, (uint)ModelRenderer.MaxCascades, 64, matrix: true);
        fragment.AssertArray(frame, 15, (uint)ModelRenderer.MaxPointLights, 16);
        fragment.AssertArray(frame, 24, (ModelRenderer.UboBytes - frameMembers[^1].Offset) / 16, 16);

        fragment.AssertWordStorage(0, waterBinding);
        if (materialBinding < 0) return;

        fragment.AssertBlock(materialSet, materialBinding, (uint)Marshal.OffsetOf<ModelRenderer.MaterialParamsUbo>(
            nameof(ModelRenderer.MaterialParamsUbo.Emissive)));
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

    public static IEnumerable<object[]> FoliageVertexKeys() => BundledRender3DFragmentKeys.FoliageKeys()
        .Where(key => key.Id is "foliage.lit" or "foliage.lit-motion" or "foliage.opaque" or "foliage.opaque-motion"
            or "foliage.prepared-lit" or "foliage.prepared-lit-motion" or "foliage.prepared-opaque" or "foliage.prepared-opaque-motion")
        .Select(key => new object[] { key.Id, key.Variant });

    [Theory, MemberData(nameof(FoliageVertexKeys))]
    public void CompiledFoliageVertexBlocksMatchTheHostPacking(string id, string variant)
    {
        var vertex = new SpirvPacking(Render3DShaderBundle.Get(id, variant).Vertex.Spirv.Span);
        var foliage = vertex.AssertNamedBlock(1, 0,
        [
            FoliageMember(nameof(FoliageUniforms.FocusRadius)),
            FoliageMember(nameof(FoliageUniforms.Density)),
            FoliageMember(nameof(FoliageUniforms.FadeWind)),
            FoliageMember(nameof(FoliageUniforms.WindTime)),
            FoliageMember(nameof(FoliageUniforms.Interactor0), "Interactors"),
            FoliageMember(nameof(FoliageUniforms.Strengths)),
            FoliageMember(nameof(FoliageUniforms.WindFade)),
            FoliageMember(nameof(FoliageUniforms.Agitation)),
            FoliageMember(nameof(FoliageUniforms.PrevFocus)),
            FoliageMember(nameof(FoliageUniforms.PrevInteractor0), "PrevInteractors"),
            FoliageMember(nameof(FoliageUniforms.PrevStrengths)),
            FoliageMember(nameof(FoliageUniforms.PrevAgitation)),
        ]);
        AssertFoliageInteractors(vertex, foliage, 4, nameof(FoliageUniforms.Interactor0),
            nameof(FoliageUniforms.Interactor1), nameof(FoliageUniforms.Interactor2), nameof(FoliageUniforms.Interactor3));
        AssertFoliageInteractors(vertex, foliage, 9, nameof(FoliageUniforms.PrevInteractor0),
            nameof(FoliageUniforms.PrevInteractor1), nameof(FoliageUniforms.PrevInteractor2), nameof(FoliageUniforms.PrevInteractor3));
        Assert.Equal(FoliageUniforms.SizeInBytes, (uint)Marshal.SizeOf<FoliageUniforms>());

        bool hasMotion = id.EndsWith("-motion", StringComparison.Ordinal);
        bool prepared = id.StartsWith("foliage.prepared-", StringComparison.Ordinal);
        if (prepared)
            vertex.AssertNamedBlock(hasMotion ? 3 : 2, 0, [("Relative", 0), ("Absolute", 16)]);

        if (!hasMotion)
        {
            if (!prepared) vertex.AssertNoBinding(2, 0);
            return;
        }

        var motion = vertex.AssertNamedBlock(2, 0,
        [
            MotionMember(nameof(MotionFrameUbo.CurViewProj)),
            MotionMember(nameof(MotionFrameUbo.PrevViewProj)),
            MotionMember(nameof(MotionFrameUbo.Params)),
        ]);
        vertex.AssertMatrix(motion[0], 0);
        vertex.AssertMatrix(motion[0], 1);
        Assert.Equal(MotionFrameUbo.SizeInBytes, (uint)Marshal.SizeOf<MotionFrameUbo>());
    }

    static (string Name, uint Offset) FoliageMember(string host, string? shader = null)
        => (shader ?? host, (uint)Marshal.OffsetOf<FoliageUniforms>(host));

    static (string Name, uint Offset) MotionMember(string host)
        => (host, (uint)Marshal.OffsetOf<MotionFrameUbo>(host));

    static void AssertFoliageInteractors(SpirvPacking vertex, uint[] block, uint member, params string[] fields)
    {
        uint first = FoliageMember(fields[0]).Offset;
        uint stride = (uint)Marshal.SizeOf<Vector4>();
        Assert.Equal(fields.Select((_, index) => first + (uint)index * stride),
            fields.Select(field => FoliageMember(field).Offset));
        vertex.AssertArray(block, member, (uint)fields.Length, stride);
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

    static uint ShadowOffset(string member) => ModelRenderer.ShadowTailOffset
        + (uint)Marshal.OffsetOf<ModelRenderer.ShadowUbo>(member);

    internal sealed class SpirvPacking
    {
        const uint MemberName = 6;
        const uint TypeArray = 28, TypeRuntimeArray = 29, TypeStruct = 30, TypePointer = 32;
        const uint Constant = 43, Variable = 59, Decorate = 71, MemberDecorate = 72;
        const uint RowMajor = 4, ArrayStride = 6, MatrixStride = 7, Binding = 33, Set = 34, Offset = 35;
        const uint Input = 1, Output = 3;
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

        internal uint[] AssertNamedBlock(int set, int binding, (string Name, uint Offset)[] expected)
        {
            uint[] block = Block(set, binding);
            var members = Enumerable.Range(0, block.Length - 1)
                .Select(member =>
                {
                    var words = Of(MemberName).Single(words => words[0] == block[0] && words[1] == member);
                    var name = MemoryMarshal.AsBytes(words.AsSpan(2));
                    return (Encoding.UTF8.GetString(name[..name.IndexOf((byte)0)]), MemberOffset(block[0], member));
                });
            Assert.Equal(expected, members);
            return block;
        }

        internal void AssertFloat4Member(uint[] block, int member)
        {
            const uint typeFloat = 22, typeVector = 23;
            uint[] vector = Assert.Single(Of(typeVector), words => words[0] == block[member + 1]);
            Assert.Equal(4u, vector[2]);
            Assert.Contains(Of(typeFloat), words => words[0] == vector[1] && words[1] == 32);
        }

        internal void AssertWordStorage(int set, int binding)
        {
            const uint typeInt = 21;
            uint[] block = Block(set, binding);
            AssertOffsets(block, [0]);
            var array = Of(TypeRuntimeArray).Single(type => type[0] == block[1]);
            Assert.Equal((uint)sizeof(uint), Decoration(array[0], ArrayStride));
            Assert.Contains(Of(typeInt), type => type[0] == array[1] && type[1] == 32 && type[2] == 0);
        }

        internal void AssertNoBinding(int set, int binding)
            => Assert.DoesNotContain(Of(Variable), words => IsBinding(words[1], set, binding));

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

        internal IEnumerable<(uint Location, GpuVertexElementFormat Format)> VertexInputs()
            => FloatInterface(Input);

        internal IEnumerable<(uint Location, GpuVertexElementFormat Format)> FragmentOutputs()
            => FloatInterface(Output);

        IEnumerable<(uint Location, GpuVertexElementFormat Format)> FloatInterface(uint storageClass)
        {
            const uint location = 30, typeFloat = 22, typeVector = 23;
            foreach (var variable in Of(Variable).Where(words => words[2] == storageClass))
            {
                if (Decoration(variable[1], location) is not uint slot) continue;
                uint type = Of(TypePointer).Single(words => words[0] == variable[0])[2];
                var vector = Of(typeVector).SingleOrDefault(words => words[0] == type);
                uint scalar = vector is null ? type : vector[1];
                Assert.Contains(Of(typeFloat), words => words[0] == scalar && words[1] == 32);
                yield return (slot, (vector?[2] ?? 1u) switch
                {
                    1 => GpuVertexElementFormat.Float1,
                    2 => GpuVertexElementFormat.Float2,
                    3 => GpuVertexElementFormat.Float3,
                    4 => GpuVertexElementFormat.Float4,
                    _ => throw new InvalidOperationException("Unexpected bundled stage interface width."),
                });
            }
        }

        internal void AssertSampledImage(int set, int binding, bool array)
        {
            const uint typeImage = 25, dim2D = 1, sampled = 1;
            uint target = BoundType(set, binding);
            var image = Of(typeImage).Single(words => words[0] == target);
            Assert.Equal((dim2D, array ? 1u : 0u, sampled), (image[2], image[4], image[6]));
        }

        uint BoundType(int set, int binding)
        {
            var variable = Of(Variable).Single(words => IsBinding(words[1], set, binding));
            return Of(TypePointer).Single(words => words[0] == variable[0])[2];
        }

        bool IsBinding(uint id, int set, int binding)
            => Decoration(id, Set) == set && Decoration(id, Binding) == binding;

        uint[] Block(int set, int binding)
        {
            uint pointee = BoundType(set, binding);
            return Of(TypeStruct).Single(words => words[0] == pointee);
        }

        void AssertOffsets(uint[] structure, uint[] expected)
            => Assert.Equal(expected, Enumerable.Range(0, structure.Length - 1)
                .Select(member => MemberOffset(structure[0], member)));

        uint MemberOffset(uint structure, int member)
            => Of(MemberDecorate).Single(words => words[0] == structure && words[1] == member && words[2] == Offset)[3];

        uint? Decoration(uint id, uint kind)
            => Of(Decorate).SingleOrDefault(words => words[0] == id && words[1] == kind)?[2];

        IEnumerable<uint[]> Of(uint opcode) => _instructions.Where(item => item.Opcode == opcode).Select(item => item.Operands);
    }
}
