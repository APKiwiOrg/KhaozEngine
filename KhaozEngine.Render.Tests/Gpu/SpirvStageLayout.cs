using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal sealed class SpirvStageLayout
{
    readonly List<SpirvInstruction> _code = [];
    readonly IReadOnlyDictionary<uint, SpirvResourceDecoration> _resources;

    internal SpirvStageLayout(ReadOnlySpan<byte> spirv)
    {
        var reader = new SpirvLocalSize.Instructions(spirv, nameof(SpirvStageLayout));
        while (reader.MoveNext())
            _code.Add(new((SpirvOpcode)reader.Opcode, reader.Current[1..].ToArray()));
        _resources = SpirvResourceDecorations.Read(spirv.ToArray(), nameof(SpirvStageLayout));
    }

    internal (uint Set, uint Binding, uint Type)[] UniformBlocks() =>
        Of(SpirvOpcode.Variable).Where(variable => variable[2] == (uint)SpirvStorageClass.Uniform)
            .Select(variable => (Id: variable[1], Type: Type(SpirvOpcode.TypePointer, variable[0])[2]))
            .Where(variable => Decorations(variable.Type, SpirvDecoration.Block).Any())
            .Select(variable => (_resources[variable.Id].Set, _resources[variable.Id].Binding, variable.Type))
            .ToArray();

    internal (uint Set, uint Binding)[] ActiveBindings()
    {
        var used = ActiveVariables();
        return _resources.Values.Where(resource => used.Contains(resource.Id))
            .Select(resource => (resource.Set, resource.Binding)).Order().ToArray();
    }

    internal (uint Set, uint Binding, GpuResourceKind Kind)[] DeclaredResourceBindings() =>
        _resources.Values.Select(resource => (resource.Set, resource.Binding, ResourceKind(resource.Id))).Order().ToArray();

    GpuResourceKind ResourceKind(uint id)
    {
        uint[] variable = Assert.Single(Of(SpirvOpcode.Variable), operands => operands[1] == id);
        uint[] pointer = Type(SpirvOpcode.TypePointer, variable[0]);
        Assert.Equal(variable[2], pointer[1]);
        uint type = pointer[2];
        var storage = (SpirvStorageClass)variable[2];

        if (storage == SpirvStorageClass.Uniform && Of(SpirvOpcode.TypeStruct).Any(operands => operands[0] == type)
            && Decorations(type, SpirvDecoration.Block).Any())
            return GpuResourceKind.UniformBuffer;
        if (storage == SpirvStorageClass.UniformConstant)
        {
            if (Of(SpirvOpcode.TypeSampler).Any(operands => operands[0] == type))
                return GpuResourceKind.Sampler;

            const uint sampled = 1;
            if (Of(SpirvOpcode.TypeImage).Any(operands => operands[0] == type && operands[6] == sampled))
                return GpuResourceKind.TextureReadOnly;
        }

        throw new NotSupportedException($"SPIR-V descriptor %{id} has unsupported storage {storage} or type %{type}.");
    }

    internal (uint Location, uint FloatBits, uint Components)[] ActiveInputs()
    {
        var used = ActiveVariables();
        return Of(SpirvOpcode.Variable)
            .Where(variable => variable[2] == (uint)SpirvStorageClass.Input && used.Contains(variable[1]))
            .SelectMany(InputLocations).Order().ToArray();
    }

    IEnumerable<(uint Location, uint FloatBits, uint Components)> InputLocations(uint[] variable)
    {
        uint id = variable[1];
        if (Decorations(id, SpirvDecoration.BuiltIn).Any()) yield break;

        uint type = Type(SpirvOpcode.TypePointer, variable[0])[2];
        if (Decorations(id, SpirvDecoration.Location).SingleOrDefault() is { } location)
        {
            bool packed = Decorations(id, SpirvDecoration.Component).Any(words => words[2] != 0);
            yield return InputLocation(location[2], type, packed);
            yield break;
        }

        uint[] structure = Of(SpirvOpcode.TypeStruct).SingleOrDefault(words => words[0] == type)
            ?? throw new NotSupportedException($"Active SPIR-V input %{id} has no supported location.");
        for (uint member = 0; member + 1 < structure.Length; member++)
        {
            if (MemberDecorations(type, member, SpirvDecoration.BuiltIn).Any()) continue;
            uint[] memberLocation = MemberDecorations(type, member, SpirvDecoration.Location).SingleOrDefault()
                ?? throw new NotSupportedException($"SPIR-V input block %{type} member {member} has no supported location.");
            bool packed = MemberDecorations(type, member, SpirvDecoration.Component).Any(words => words[3] != 0);
            yield return InputLocation(memberLocation[3], structure[member + 1], packed);
        }
    }

    (uint Location, uint FloatBits, uint Components) InputLocation(uint location, uint type, bool packed)
    {
        if (packed) throw new NotSupportedException($"SPIR-V input location {location} has a nonzero component offset.");
        var (bits, components) = FloatShape(type);
        return (location, bits, components);
    }

    HashSet<uint> ActiveVariables() => SpirvInterfaceUses.Read(_code);

    internal uint[] MemberTypes(uint block) => Type(SpirvOpcode.TypeStruct, block)[1..];

    internal string MemberName(uint block, uint index)
    {
        var name = Assert.Single(Of(SpirvOpcode.MemberName), words => words[0] == block && words[1] == index);
        var text = MemoryMarshal.AsBytes(name.AsSpan(2));
        return Encoding.UTF8.GetString(text[..text.IndexOf((byte)0)]);
    }

    internal uint MemberOffset(uint block, uint index) => MemberDecoration(block, index, SpirvDecoration.Offset);

    internal SpirvMemberLayout MemberLayout(uint block, uint index, uint type, bool unwrapArray)
    {
        if (unwrapArray && Of(SpirvOpcode.TypeStruct).SingleOrDefault(words => words[0] == type) is { } wrapper)
        {
            block = type;
            index = 0;
            Assert.Equal(0u, MemberOffset(block, index));
            type = Assert.Single(wrapper[1..]);
        }

        uint length = 0, arrayStride = 0;
        if (Of(SpirvOpcode.TypeArray).SingleOrDefault(words => words[0] == type) is { } array)
        {
            length = Assert.Single(Of(SpirvOpcode.Constant), words => words[1] == array[2])[2];
            arrayStride = Assert.Single(Decorations(type, SpirvDecoration.ArrayStride))[2];
            type = array[1];
        }
        Assert.DoesNotContain(Of(SpirvOpcode.TypeArray), array => array[0] == type);
        Assert.DoesNotContain(Of(SpirvOpcode.TypeRuntimeArray), array => array[0] == type);

        uint columns = 1, matrixStride = 0;
        bool rowMajor = false;
        if (Of(SpirvOpcode.TypeMatrix).SingleOrDefault(words => words[0] == type) is { } matrix)
        {
            columns = matrix[2];
            matrixStride = MemberDecoration(block, index, SpirvDecoration.MatrixStride);
            rowMajor = MemberDecorations(block, index, SpirvDecoration.RowMajor).Any();
            type = matrix[1];
        }

        var (floatBits, components) = FloatShape(type);
        uint bytes = arrayStride != 0 ? length * arrayStride
            : matrixStride != 0 ? matrixStride * (rowMajor ? components : columns)
            : floatBits / 8 * components;
        return new(bytes, floatBits, components, columns, length, arrayStride, matrixStride, rowMajor);
    }

    (uint Bits, uint Components) FloatShape(uint type)
    {
        var vector = Of(SpirvOpcode.TypeVector).SingleOrDefault(words => words[0] == type);
        uint scalar = vector?[1] ?? type;
        uint[] floatType = Of(SpirvOpcode.TypeFloat).SingleOrDefault(words => words[0] == scalar)
            ?? throw new NotSupportedException($"SPIR-V type %{type} is outside the supported float scalar and vector shapes.");
        return (floatType[1], vector?[2] ?? 1u);
    }

    uint MemberDecoration(uint block, uint index, SpirvDecoration kind)
        => Assert.Single(MemberDecorations(block, index, kind))[3];

    IEnumerable<uint[]> MemberDecorations(uint block, uint index, SpirvDecoration kind)
        => Of(SpirvOpcode.MemberDecorate)
            .Where(words => words[0] == block && words[1] == index && words[2] == (uint)kind);

    IEnumerable<uint[]> Decorations(uint id, SpirvDecoration kind)
        => Of(SpirvOpcode.Decorate).Where(words => words[0] == id && words[1] == (uint)kind);

    uint[] Type(SpirvOpcode opcode, uint id) => Assert.Single(Of(opcode), words => words[0] == id);

    IEnumerable<uint[]> Of(SpirvOpcode opcode)
        => _code.Where(instruction => instruction.Opcode == opcode).Select(instruction => instruction.Operands);
}

internal readonly record struct SpirvMemberLayout(
    uint Size, uint FloatBits, uint Components, uint Columns, uint ArrayLength, uint ArrayStride, uint MatrixStride, bool RowMajor);
