using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu.Internal;
using BuiltIn = KhaozEngine.Tests.Gpu.SpirvBuiltIn;
using Decoration = KhaozEngine.Tests.Gpu.SpirvDecoration;
using ExecutionModel = KhaozEngine.Tests.Gpu.SpirvExecutionModel;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;
using StorageClass = KhaozEngine.Tests.Gpu.SpirvStorageClass;

namespace KhaozEngine.Tests.Render3D;

internal sealed class CoverageSpirvProjection
{
    readonly record struct Instruction(Op Opcode, uint[] Words, uint Function, int Offset);
    readonly record struct Address(uint Root, uint[]? Path);
    readonly record struct Projection(uint Call, bool Clamped);

    readonly Dictionary<uint, Instruction> values = [];
    readonly Dictionary<uint, uint> constants = [];
    readonly Dictionary<uint, List<uint>> parameters = [];
    readonly Dictionary<uint, List<uint>> returns = [];
    readonly List<Instruction> stores = [];
    readonly List<Instruction> functionInstructions = [];
    readonly Dictionary<uint, Address?> addresses = [];
    readonly HashSet<uint> precise = [];
    readonly Dictionary<uint, BuiltIn> builtIns = [];
    readonly Dictionary<uint, uint> locations = [];
    readonly HashSet<uint> glslImports = [];
    readonly HashSet<uint> tracing = [];
    readonly uint entry;
    readonly bool cascade;
    readonly bool motion;

    internal CoverageSpirvProjection(ReadOnlySpan<byte> bytes, string id)
    {
        cascade = id.StartsWith("coverage.cascade", StringComparison.Ordinal);
        motion = id.EndsWith("-motion", StringComparison.Ordinal);
        uint function = 0;
        int offset = 5;
        var instructions = new SpirvLocalSize.Instructions(bytes, id);
        while (instructions.MoveNext())
        {
            uint[] words = instructions.Current.ToArray();
            var op = (Op)instructions.Opcode;
            var item = new Instruction(op, words, function, offset);
            if (function != 0) functionInstructions.Add(item);
            switch (op)
            {
                case Op.EntryPoint when words[1] == (uint)ExecutionModel.Vertex:
                    entry = words[2];
                    break;
                case Op.ExtInstImport when words.Length == 6 && words[2] == 0x4c534c47 && words[3] == 0x6474732e
                    && words[4] == 0x3035342e && words[5] == 0:
                    glslImports.Add(words[1]);
                    break;
                case Op.Decorate when words[2] == (uint)Decoration.NoContraction:
                    precise.Add(words[1]);
                    break;
                case Op.Decorate when words[2] == (uint)Decoration.BuiltIn:
                    builtIns.Add(words[1], (BuiltIn)words[3]);
                    break;
                case Op.Decorate when words[2] == (uint)Decoration.Location:
                    locations.Add(words[1], words[3]);
                    break;
                case Op.Constant when words.Length == 4:
                    constants.Add(words[2], words[3]);
                    break;
                case Op.Function:
                    function = words[2];
                    parameters.Add(function, []);
                    returns.Add(function, []);
                    break;
                case Op.FunctionParameter:
                    parameters[function].Add(words[2]);
                    values.Add(words[2], item);
                    break;
                case Op.FunctionEnd:
                    function = 0;
                    break;
                case Op.ReturnValue:
                    returns[function].Add(words[1]);
                    break;
                case Op.Store:
                    stores.Add(item);
                    break;
                case Op.Variable or Op.AccessChain or Op.InBoundsAccessChain or Op.Load or Op.CompositeExtract or Op.CompositeConstruct
                    or Op.FunctionCall or Op.FMul or Op.FAdd or Op.Phi or Op.Select or Op.ExtInst or Op.CopyObject:
                    values.Add(words[2], item);
                    break;
            }
            offset += words.Length;
        }
    }

    internal bool HasOrderedOutputs()
    {
        if (entry == 0 || !TryOutput(FindPosition(), out var clip) || clip.Length != 1)
            return false;
        if (cascade) return true;
        if (!IsTransform(values[clip[0]].Words[5])) return false;
        if (!motion) return true;

        if (!TryOutput(FindOutput(10), out var current) || current.Length != 1
            || !TryOutput(FindOutput(11), out var previous) || previous.Length != 2 || !previous.Contains(current[0]))
            return false;
        uint world = values[clip[0]].Words[5];
        uint history = previous.Single(value => value != current[0]);
        uint previousWorld = values[history].Words[5];
        return current[0] != clip[0] && history != clip[0] && values[current[0]].Words[5] == world
            && previousWorld != world && IsTransform(previousWorld);
    }

    internal byte[] BypassCascadePosition(ReadOnlySpan<byte> bytes)
    {
        var position = stores.Single(store => store.Function == entry && store.Words[1] == FindPosition());
        var projected = values.Values.Single(value => value.Function == entry && value.Opcode == Op.FunctionCall
            && IsTransform(value.Words[2]));
        byte[] mutant = bytes.ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
            mutant.AsSpan((position.Offset + 2) * sizeof(uint)), projected.Words[5]);
        return mutant;
    }

    internal byte[] SwapDotLanes(ReadOnlySpan<byte> bytes)
    {
        var projected = values.Values.First(value => value.Function == entry && value.Opcode == Op.FunctionCall
            && IsTransform(value.Words[2]));
        uint transform = projected.Words[3];
        uint vector = returns[transform].Single();
        uint reducer = values[values[vector].Words[3]].Words[3];
        byte[] mutant = bytes.ToArray();
        foreach (var extract in values.Values.Where(value => value.Function == reducer
            && value.Opcode == Op.CompositeExtract && value.Words[4] < 2))
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
                mutant.AsSpan((extract.Offset + 4) * sizeof(uint)), 1 - extract.Words[4]);
        return mutant;
    }

    uint FindPosition() => builtIns.Where(pair => pair.Value == BuiltIn.Position && IsOutput(pair.Key))
        .Select(pair => pair.Key).SingleOrDefault();

    uint FindOutput(uint location) => locations.Where(pair => pair.Value == location && IsOutput(pair.Key))
        .Select(pair => pair.Key).SingleOrDefault();

    bool IsOutput(uint id) => values.TryGetValue(id, out var value)
        && value.Opcode == Op.Variable && value.Words[3] == (uint)StorageClass.Output;

    bool TryOutput(uint destination, out uint[] calls)
    {
        calls = [];
        var output = stores.Where(store => store.Function == entry && store.Words[1] == destination).ToArray();
        if (output.Length != 1 || !HasModeledMemoryUses(new(destination, []), entry, int.MaxValue, output: true, clamp: false))
            return false;
        for (uint lane = 0; lane < 4; lane++)
        {
            var roots = Trace(output[0].Words[2], [lane], null, cascade && lane == 2);
            if (roots is null || roots.Any(root => root.Clamped != (cascade && lane == 2))) return false;
            uint[] laneCalls = roots.Select(root => root.Call).Distinct().Order().ToArray();
            if (lane == 0) calls = laneCalls;
            else if (!calls.SequenceEqual(laneCalls)) return false;
        }
        return calls.Length > 0;
    }

    Projection[]? Trace(uint id, uint[] path, IReadOnlyDictionary<uint, uint>? arguments, bool mayClamp)
    {
        if (!tracing.Add(id)) return null;
        try { return TraceValue(id, path, arguments, mayClamp); }
        finally { tracing.Remove(id); }
    }

    Projection[]? TraceValue(uint id, uint[] path, IReadOnlyDictionary<uint, uint>? arguments, bool mayClamp)
    {
        if (!values.TryGetValue(id, out var item)) return null;
        var words = item.Words;
        switch (item.Opcode)
        {
            case Op.CompositeExtract:
                return Trace(words[3], [.. words[4..], .. path], arguments, mayClamp);
            case Op.Load:
                return ReadLocal(item, path, arguments, mayClamp);
            case Op.CopyObject:
                return Trace(words[3], path, arguments, mayClamp);
            case Op.FunctionParameter when arguments is not null && arguments.TryGetValue(id, out uint supplied):
                return Trace(supplied, path, null, mayClamp);
            case Op.FunctionCall when path.Length == 1 && IsTransform(id):
                return [new(id, false)];
            case Op.FunctionCall when cascade && arguments is null && TryReturn(words[3], out uint returned)
                && parameters[words[3]].Count == words.Length - 4:
                return Trace(returned, path, parameters[words[3]].Zip(words[4..]).ToDictionary(pair => pair.First, pair => pair.Second), mayClamp);
            case Op.ExtInst when mayClamp && path.Length == 0 && IsDepthClamp(id):
                return Trace(words[5], path, arguments, false)?.Select(root => root with { Clamped = true }).ToArray();
            case Op.Phi when motion && words.Length == 7:
                return Alternatives(words[3], words[5]);
            case Op.Select when motion && words.Length == 6:
                return Alternatives(words[4], words[5]);
            default:
                return null;
        }

        Projection[]? Alternatives(uint a, uint b)
        {
            var first = Trace(a, path, arguments, mayClamp);
            var second = Trace(b, path, arguments, mayClamp);
            return first is null || second is null ? null : [.. first, .. second];
        }
    }

    Projection[]? ReadLocal(Instruction load, uint[] path, IReadOnlyDictionary<uint, uint>? arguments, bool mayClamp)
    {
        if (FindAddress(load.Words[3]) is not { Path: { } loadPath } address) return null;
        uint[] member = [.. loadPath, .. path];
        uint[] projection = member.Length == 0 ? [] : member[..^1];
        if (!HasModeledMemoryUses(new(address.Root, projection), load.Function, load.Offset,
            output: false, clamp: arguments is not null)) return null;
        var writes = new List<(Instruction Store, int Fields)>();
        foreach (var store in stores)
        {
            if (store.Function != load.Function || store.Offset >= load.Offset
                || FindAddress(store.Words[1]) is not { Path: { } storePath } target || target.Root != address.Root
                || !member.AsSpan().StartsWith(storePath)) continue;
            if (writes.Any(previous => previous.Fields == storePath.Length)) return null;
            writes.Add((store, storePath.Length));
        }
        if (writes.Count == 0) return null;
        var (write, fields) = writes[^1];
        return Trace(write.Words[2], member[fields..], arguments, mayClamp);
    }

    bool HasModeledMemoryUses(Address address, uint function, int before, bool output, bool clamp)
    {
        var path = address.Path!;
        foreach (var instruction in functionInstructions)
        {
            if (instruction.Offset >= before || (!output && instruction.Function != function)) continue;
            var words = instruction.Words;
            for (int operand = 1; operand < words.Length; operand++)
            {
                if (FindAddress(words[operand]) is not { } pointer || pointer.Root != address.Root) continue;
                if (pointer.Path is { } part && !part.AsSpan().StartsWith(path) && !path.AsSpan().StartsWith(part)) continue;
                if (instruction.Opcode == Op.Variable && operand == 2) continue;
                if (instruction.Opcode is Op.AccessChain or Op.InBoundsAccessChain && operand is 2 or 3) continue;
                if (instruction.Opcode == Op.Load && operand == 3 && pointer.Path is not null) continue;
                if (instruction.Opcode == Op.Store && operand == 1 && instruction.Function == function
                    && pointer.Path is { } target && (path.AsSpan().StartsWith(target)
                        || (clamp && path.Length == 0 && target is [2] && IsDepthClamp(words[2])))) continue;
                return false;
            }
        }
        return true;
    }

    bool IsDepthClamp(uint id) => Read(id, Op.ExtInst, out var words) && words.Length == 7
        && glslImports.Contains(words[3]) && words[4] is 40 or 80
        && constants.TryGetValue(words[6], out uint zero) && zero == 0;

    Address? FindAddress(uint id)
    {
        if (!addresses.TryGetValue(id, out var address))
            addresses[id] = address = ReadAddress(id);
        return address;
    }

    Address? ReadAddress(uint id)
    {
        if (!values.TryGetValue(id, out var value)) return null;
        if (value.Opcode == Op.Variable && value.Words[3] is (uint)StorageClass.Function or (uint)StorageClass.Output)
            return new(id, []);
        if (value.Opcode is not (Op.AccessChain or Op.InBoundsAccessChain) || FindAddress(value.Words[3]) is not { } parent)
            return null;
        if (parent.Path is null) return parent;
        var indices = value.Words[4..];
        for (int i = 0; i < indices.Length; i++)
            if (!constants.TryGetValue(indices[i], out indices[i])) return new(parent.Root, null);
        return new(parent.Root, [.. parent.Path, .. indices]);
    }

    bool IsTransform(uint id)
    {
        if (!Read(id, Op.FunctionCall, out var call) || call.Length != 6
            || !TryReturn(call[3], out uint returned) || parameters[call[3]] is not [uint matrix, uint position]
            || !Read(returned, Op.CompositeConstruct, out var vector) || vector.Length != 7) return false;
        uint? reducer = null;
        for (int row = 0; row < 4; row++)
        {
            if (!Read(vector[row + 3], Op.FunctionCall, out var dot) || dot.Length != 6
                || !Read(dot[4], Op.CompositeExtract, out var source) || source.Length != 5
                || source[3] != matrix || source[4] != row || dot[5] != position) return false;
            if (reducer is { } known && known != dot[3]) return false;
            reducer ??= dot[3];
        }
        return IsOrderedDot(reducer!.Value);
    }

    bool IsOrderedDot(uint function)
    {
        return parameters[function] is [uint row, uint vector] && TryReturn(function, out uint result)
            && Arithmetic(result, Op.FAdd, out uint xyz, out uint w)
            && Arithmetic(xyz, Op.FAdd, out uint xy, out uint z)
            && Arithmetic(xy, Op.FAdd, out uint x, out uint y)
            && Product(x, 0, row, vector) && Product(y, 1, row, vector)
            && Product(z, 2, row, vector) && Product(w, 3, row, vector);
    }

    bool Product(uint id, uint lane, uint row, uint vector) => Arithmetic(id, Op.FMul, out uint left, out uint right)
        && Component(left, row, lane) && Component(right, vector, lane);

    bool Component(uint id, uint vector, uint lane) => Read(id, Op.CompositeExtract, out var words)
        && words.Length == 5 && words[3] == vector && words[4] == lane;

    bool Arithmetic(uint id, Op operation, out uint left, out uint right)
    {
        left = right = 0;
        if (precise.Contains(id) && Read(id, operation, out var direct))
        {
            (left, right) = (direct[3], direct[4]);
            return true;
        }
        if (!Read(id, Op.FunctionCall, out var call) || call.Length != 6
            || parameters[call[3]] is not [uint a, uint b] || !TryReturn(call[3], out uint result)
            || !precise.Contains(result) || !Read(result, operation, out var helper)
            || helper[3] != a || helper[4] != b) return false;
        (left, right) = (call[4], call[5]);
        return true;
    }

    bool TryReturn(uint function, out uint value)
    {
        value = 0;
        if (!returns.TryGetValue(function, out var found) || found.Count != 1) return false;
        value = found[0];
        return true;
    }

    bool Read(uint id, Op operation, out uint[] words)
    {
        if (values.TryGetValue(id, out var value) && value.Opcode == operation)
        {
            words = value.Words;
            return true;
        }
        words = [];
        return false;
    }
}
