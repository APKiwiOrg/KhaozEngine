using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal sealed class OceanSpirvMetadata
{
    const uint TypeFloat = 22, TypeVector = 23, TypeImage = 25, TypeArray = 28, TypeRuntimeArray = 29;
    const uint TypeStruct = 30, TypePointer = 32;
    const uint Constant = 43, Variable = 59, Load = 61, Decorate = 71, MemberDecorate = 72;
    const uint ImageRead = 98, ImageWrite = 99, ControlBarrier = 224, MemoryBarrier = 225;
    const uint Uniform = 2, Workgroup = 4, StorageBuffer = 12;
    const uint Block = 2, BufferBlock = 3, ArrayStride = 6, Location = 30, Binding = 33, Offset = 35;

    readonly List<(uint Op, uint[] Words)> _instructions = [];

    internal OceanSpirvMetadata(ReadOnlySpan<byte> spirv)
    {
        var reader = new SpirvLocalSize.Instructions(spirv, "ocean FFT");
        while (reader.MoveNext())
            _instructions.Add((reader.Opcode, reader.Current[1..].ToArray()));
    }

    internal (int CascadeCount, int[] Offsets, int Bytes) UniformLayout()
    {
        uint uniformPointer = Of(Variable).Single(words => words[2] == Uniform
            && HasDecoration(PointeeType(words[0]), Block))[0];
        uint block = PointeeType(uniformPointer);
        var fields = Of(TypeStruct).Single(words => words[0] == block);
        Assert.Equal(4, fields.Length);
        uint array = fields[1];
        if (Of(TypeStruct).SingleOrDefault(words => words[0] == array) is { } wrapper)
        {
            Assert.Equal(2, wrapper.Length);
            Assert.Equal(0, FieldOffset(array, 0));
            array = wrapper[1];
        }
        var cascade = Of(TypeArray).Single(words => words[0] == array);
        int count = Literal(cascade[2]);
        int stride = (int)Of(Decorate).Single(words => words[0] == cascade[0] && words[1] == ArrayStride)[2];
        foreach (uint vector in new[] { cascade[1], fields[2], fields[3] })
            Assert.Equal(16, VectorBytes(vector));
        Assert.Equal(16, stride);
        int timing = FieldOffset(block, 1);
        int foaming = FieldOffset(block, 2);
        int[] offsets = [.. Enumerable.Range(0, count).Select(i => FieldOffset(block, 0) + i * stride), timing, foaming];
        return (count, offsets, foaming + VectorBytes(fields[3]));
    }

    internal (int Binding, int Stride)[] StorageStrides()
        => Of(Variable).Where(words => words[2] == StorageBuffer
            || words[2] == Uniform && HasDecoration(PointeeType(words[0]), BufferBlock)).Select(variable =>
        {
            var block = Of(TypeStruct).Single(words => words[0] == PointeeType(variable[0]));
            var elements = Of(TypeRuntimeArray).Single(words => words[0] == block[1]);
            return ((int)DecorationOf(variable[1], Binding), (int)DecorationOf(elements[0], ArrayStride));
        }).OrderBy(pair => pair.Item1).ToArray();

    internal int WorkgroupBytes()
    {
        uint scratch = Pointee(Workgroup);
        var array = Of(TypeArray).Single(words => words[0] == scratch);
        Assert.Equal(8, VectorBytes(array[1]));
        return VectorBytes(array[1]) * Literal(array[2]);
    }

    internal void AssertWorkgroupBarriers()
    {
        const int WorkgroupScope = 2, AcquireReleaseWorkgroupMemory = 0x108;
        var barriers = Of(ControlBarrier).ToArray();
        Assert.Equal(3, barriers.Length);
        Assert.All(barriers, operands => Assert.Equal((WorkgroupScope, WorkgroupScope, AcquireReleaseWorkgroupMemory),
            (Literal(operands[0]), Literal(operands[1]), Literal(operands[2]))));
        Assert.Empty(Of(MemoryBarrier));
    }

    internal void AssertStoreOnlyRgba16fArray()
    {
        const uint Dim2D = 1, Arrayed = 1, Storage = 2, Rgba16f = 2;
        uint[] image = Assert.Single(Of(TypeImage));
        Assert.Equal((Dim2D, Arrayed, Storage, Rgba16f), (image[2], image[4], image[6], image[7]));
        Assert.NotEmpty(Of(ImageWrite));
        Assert.Empty(Of(ImageRead));
    }

    internal void AssertSampledTexture2D(uint binding, bool arrayed)
    {
        const uint UniformConstant = 0, Dim2D = 1, Sampled = 1;
        uint[] variable = Assert.Single(Of(Variable), words => words[2] == UniformConstant
            && HasDecoration(words[1], Binding) && DecorationOf(words[1], Binding) == binding);
        uint type = PointeeType(variable[0]);
        uint[] image = Assert.Single(Of(TypeImage), words => words[0] == type);
        Assert.Equal((Dim2D, arrayed ? 1u : 0u, Sampled), (image[2], image[4], image[6]));
    }

    internal void AssertTexelFetch(uint binding)
    {
        const uint ImageFetch = 95, Lod = 2, VectorShuffle = 79, Construct = 80, ConvertFToS = 110;
        const uint Store = 62, BuiltIn = 11, FragCoord = 15;
        uint id = Assert.Single(Of(Decorate), words => words[1] == Binding && words[2] == binding)[0];
        var images = Of(Load).Where(words => words[2] == id).Select(words => words[1]).ToHashSet();
        uint[] fetch = Assert.Single(Of(ImageFetch), words => images.Contains(words[2]));
        Assert.Equal(6, fetch.Length);
        Assert.Equal(Lod, fetch[4]);
        Assert.Equal(0, Literal(fetch[5]));

        uint converted = fetch[3];
        if (Of(VectorShuffle).SingleOrDefault(w => w[1] == converted) is { } coord)
        {
            Assert.Equal(new uint[] { 0, 1 }, coord[4..]);
            Assert.Equal(coord[2], coord[3]);
            uint[] address = Assert.Single(Of(Construct), w => w[1] == coord[2]);
            converted = address[2];
        }
        uint[] convert = Assert.Single(Of(ConvertFToS), w => w[1] == converted);
        uint pixel = convert[2];
        if (Of(Load).SingleOrDefault(w => w[1] == pixel) is { } savedPixel)
            pixel = Assert.Single(Of(Store), w => w[0] == savedPixel[2])[1];
        uint[] xy = Assert.Single(Of(VectorShuffle), w => w[1] == pixel);
        Assert.Equal(new uint[] { 0, 1 }, xy[4..]);
        Assert.Equal(xy[2], xy[3]);
        uint[] position = Assert.Single(Of(Load), w => w[1] == xy[2]);
        Assert.Equal(FragCoord, DecorationOf(position[2], BuiltIn));
    }

    internal (uint Location, GpuVertexElementFormat Format)[] VertexInputs()
        => LocatedVertexVariables()
            .Select(w => (Location: DecorationOf(w[1], Location), Format: FloatInputFormat(PointeeType(w[0]))))
            .OrderBy(input => input.Location).ToArray();

    IEnumerable<uint[]> LocatedVertexVariables()
    {
        const uint Input = 1;
        return Of(Variable).Where(w => w[2] == Input && HasDecoration(w[1], Location));
    }

    internal static OceanSpirvMetadata WithIntegerVertexComponents(ReadOnlySpan<byte> spirv)
    {
        const uint TypeInt = 21;
        var metadata = new OceanSpirvMetadata(spirv);
        uint type = metadata.PointeeType(metadata.LocatedVertexVariables().First()[0]);
        uint scalar = metadata.Of(TypeVector).SingleOrDefault(w => w[0] == type)?[1] ?? type;
        int index = metadata._instructions.FindIndex(i => i.Op == TypeFloat && i.Words[0] == scalar);
        Assert.True(index >= 0);
        uint bits = metadata._instructions[index].Words[1];
        metadata._instructions[index] = (TypeInt, [scalar, bits, 1]);
        return metadata;
    }

    GpuVertexElementFormat FloatInputFormat(uint type)
    {
        uint[]? vector = Of(TypeVector).SingleOrDefault(w => w[0] == type);
        uint[] scalar = Assert.Single(Of(TypeFloat), w => w[0] == (vector?[1] ?? type));
        Assert.Equal(32u, scalar[1]);
        return (vector?[2] ?? 1u) switch
        {
            1 => GpuVertexElementFormat.Float1,
            2 => GpuVertexElementFormat.Float2,
            3 => GpuVertexElementFormat.Float3,
            4 => GpuVertexElementFormat.Float4,
            _ => throw new InvalidOperationException("Unexpected shader vertex input width."),
        };
    }

    internal static byte[] WithChangedPixelFetch(ReadOnlySpan<byte> spirv, uint binding, bool mip)
    {
        var metadata = new OceanSpirvMetadata(spirv);
        const uint ImageFetch = 95, CompositeConstant = 44, IAdd = 128, Function = 54;
        uint texture = Assert.Single(metadata.Of(Decorate), w => w[1] == Binding && w[2] == binding)[0];
        uint image = Assert.Single(metadata.Of(Load), w => w[2] == texture
            && metadata.Of(ImageFetch).Any(fetch => fetch[2] == w[1]))[1];
        uint[] fetch = Assert.Single(metadata.Of(ImageFetch), w => w[2] == image);
        uint[] zero = Assert.Single(metadata.Of(Constant), w => w[1] == fetch[5]);
        uint one = metadata.Of(Constant).First(w => w[0] == zero[0] && w[2] == 1)[1];
        uint[] words = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(spirv).ToArray();
        int fetchIndex = metadata._instructions.FindIndex(i => ReferenceEquals(i.Words, fetch));
        int offset = 5 + metadata._instructions.Take(fetchIndex).Sum(i => i.Words.Length + 1);
        if (mip)
        {
            words[offset + 6] = one;
            return System.Runtime.InteropServices.MemoryMarshal.AsBytes(words.AsSpan()).ToArray();
        }

        const uint VectorShuffle = 79;
        uint coordinateType = Assert.Single(metadata.Of(VectorShuffle), w => w[1] == fetch[3])[0];
        uint offsetVector = words[3]++, shiftedPixel = words[3]++;
        int firstFunction = 5 + metadata._instructions.TakeWhile(i => i.Op != Function).Sum(i => i.Words.Length + 1);
        words[offset + 4] = shiftedPixel;
        uint[] changed = [..words[..firstFunction],
            (5u << 16) | CompositeConstant, coordinateType, offsetVector, one, one,
            ..words[firstFunction..offset],
            (5u << 16) | IAdd, coordinateType, shiftedPixel, fetch[3], offsetVector,
            ..words[offset..]];
        return System.Runtime.InteropServices.MemoryMarshal.AsBytes(changed.AsSpan()).ToArray();
    }

    int VectorBytes(uint id)
    {
        var vector = Of(TypeVector).Single(words => words[0] == id);
        int componentBits = (int)Of(TypeFloat).Single(words => words[0] == vector[1])[1];
        return componentBits / 8 * (int)vector[2];
    }

    uint Pointee(uint storage)
    {
        uint pointer = Of(Variable).Single(words => words[2] == storage)[0];
        return PointeeType(pointer);
    }

    uint PointeeType(uint pointer) => Of(TypePointer).Single(words => words[0] == pointer)[2];

    uint DecorationOf(uint id, uint kind)
        => Of(Decorate).Single(words => words[0] == id && words[1] == kind)[2];

    bool HasDecoration(uint id, uint kind)
        => Of(Decorate).Any(words => words[0] == id && words[1] == kind);

    int FieldOffset(uint id, uint member)
        => (int)Of(MemberDecorate).Single(words => words[0] == id && words[1] == member && words[2] == Offset)[3];

    int Literal(uint id) => (int)Of(Constant).Single(words => words[1] == id)[2];

    IEnumerable<uint[]> Of(uint opcode) => _instructions.Where(item => item.Op == opcode).Select(item => item.Words);
}
