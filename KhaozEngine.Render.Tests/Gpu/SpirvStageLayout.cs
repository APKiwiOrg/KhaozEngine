using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal sealed class SpirvStageLayout
{
    readonly record struct Instruction(SpirvOpcode Opcode, uint[] Operands);
    readonly List<Instruction> _code = [];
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

    internal (uint Location, uint FloatBits, uint Components)[] ActiveInputs()
    {
        var used = ActiveVariables();
        return Of(SpirvOpcode.Variable)
            .Where(variable => variable[2] == (uint)SpirvStorageClass.Input && used.Contains(variable[1]))
            .SelectMany(variable => Decorations(variable[1], SpirvDecoration.Location).Select(location =>
            {
                var (bits, components) = FloatShape(Type(SpirvOpcode.TypePointer, variable[0])[2]);
                return (location[2], bits, components);
            })).Order().ToArray();
    }

    HashSet<uint> ActiveVariables()
    {
        var used = new HashSet<uint>();
        foreach (var (opcode, operands) in _code)
        {
            switch (opcode)
            {
                case SpirvOpcode.Load or SpirvOpcode.AccessChain or SpirvOpcode.InBoundsAccessChain
                    or SpirvOpcode.PtrAccessChain or SpirvOpcode.InBoundsPtrAccessChain or SpirvOpcode.CopyObject:
                    used.Add(operands[2]);
                    break;
                case SpirvOpcode.FunctionCall:
                    used.UnionWith(operands[3..]);
                    break;
            }
        }
        return used;
    }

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
        return (Type(SpirvOpcode.TypeFloat, vector?[1] ?? type)[1], vector?[2] ?? 1u);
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
