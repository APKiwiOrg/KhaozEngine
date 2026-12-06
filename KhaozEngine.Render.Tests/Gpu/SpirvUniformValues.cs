using System;
using System.Collections.Generic;
using System.Linq;
using Decoration = KhaozEngine.Tests.Gpu.SpirvDecoration;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;
using StorageClass = KhaozEngine.Tests.Gpu.SpirvStorageClass;

namespace KhaozEngine.Tests.Gpu;

internal sealed class SpirvUniformValues
{
    readonly HashSet<uint> _uniform = [];
    readonly HashSet<uint> _bufferRoots = [];
    readonly HashSet<uint> _blocks = [];
    readonly HashSet<uint> _excluded = [];
    readonly Dictionary<uint, uint> _elementTypes = [];
    readonly Dictionary<uint, uint[]> _addresses = [];
    readonly Dictionary<uint, uint> _loads = [];
    readonly Dictionary<uint, uint[]> _expressions = [];

    internal void Read(Op op, ReadOnlySpan<uint> w)
    {
        switch (op)
        {
            case Op.Decorate when w[2] == (uint)Decoration.Block:
                _blocks.Add(w[1]);
                break;
            case Op.Decorate when w[2] is (uint)Decoration.BuiltIn or (uint)Decoration.BufferBlock:
            case Op.MemberDecorate when w[3] == (uint)Decoration.BuiltIn:
                _excluded.Add(w[1]);
                break;
            case Op.TypeArray or Op.TypeRuntimeArray:
                _elementTypes.Add(w[1], w[2]);
                break;
            case Op.TypePointer:
                _elementTypes.Add(w[1], w[3]);
                break;
            case Op.Variable when w[3] is (uint)StorageClass.Uniform or (uint)StorageClass.PushConstant:
                uint type = w[1];
                while (_elementTypes.TryGetValue(type, out uint element)) type = element;
                if (_blocks.Contains(type) && !_excluded.Contains(type) && !_excluded.Contains(w[2]))
                    _bufferRoots.Add(w[2]);
                break;
            case Op.AccessChain or Op.InBoundsAccessChain or Op.PtrAccessChain or Op.InBoundsPtrAccessChain:
                _addresses.Add(w[2], w[3..].ToArray());
                break;
            case Op.Load:
                _loads.Add(w[2], w[3]);
                break;
            case Op.ConstantTrue or Op.ConstantFalse or Op.Constant or Op.ConstantNull:
            case Op.SpecConstantTrue or Op.SpecConstantFalse or Op.SpecConstant:
                _uniform.Add(w[2]);
                break;
            case Op.VectorShuffle when !w[5..].Contains(uint.MaxValue):
            case Op.CompositeInsert:
                _expressions.Add(w[2], [w[3], w[4]]);
                break;
            case Op.CompositeExtract:
            case Op.CopyObject:
                _expressions.Add(w[2], [w[3]]);
                break;
            case Op.ConstantComposite or Op.SpecConstantComposite or Op.CompositeConstruct:
            case Op.VectorExtractDynamic or Op.VectorInsertDynamic or Op.Transpose:
            case var arithmetic when arithmetic.IsPureArithmetic():
                _expressions.Add(w[2], w[3..].ToArray());
                break;
        }
    }

    internal void RecordPureExtInst(ReadOnlySpan<uint> w) => _expressions.Add(w[2], w[5..].ToArray());

    internal bool IsUniform(uint id) => IsUniform(id, assumedCounter: 0);

    internal bool IsUniform(uint id, uint assumedCounter)
    {
        if (_excluded.Contains(id)) return false;
        if (id == assumedCounter || _uniform.Contains(id)) return true;
        bool proved = _loads.TryGetValue(id, out uint address)
            ? IsBufferAddress(address, assumedCounter)
            : _expressions.TryGetValue(id, out var inputs) && inputs.All(input => IsUniform(input, assumedCounter));
        if (proved && assumedCounter == 0) _uniform.Add(id);
        return proved;
    }

    bool IsBufferAddress(uint id, uint assumedCounter)
    {
        if (_bufferRoots.Contains(id)) return true;
        return _addresses.TryGetValue(id, out var chain) &&
            IsBufferAddress(chain[0], assumedCounter) && chain.Skip(1).All(index => IsUniform(index, assumedCounter));
    }

    internal void AcceptCounter(uint id) => _uniform.Add(id);

    internal bool ProvePhi(uint result, uint[] incoming, Func<uint, bool> uniformEdge)
    {
        if (_uniform.Contains(result)) return false;
        for (int i = 0; i < incoming.Length; i += 2)
            if (!IsUniform(incoming[i]) || !uniformEdge(incoming[i + 1])) return false;
        return _uniform.Add(result);
    }
}
