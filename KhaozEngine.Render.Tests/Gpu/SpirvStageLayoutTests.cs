using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Xunit;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Gpu;

public sealed class SpirvStageLayoutTests
{
    [Theory]
    [InlineData(InterfacePath.DirectCall, true)]
    [InlineData(InterfacePath.Uncalled, false)]
    [InlineData(InterfacePath.DisconnectedBlock, false)]
    [InlineData(InterfacePath.SelectionMerge, true)]
    [InlineData(InterfacePath.LoopContinue, true)]
    [InlineData(InterfacePath.LoopMerge, true)]
    public void TheInterfaceOnlyIncludesPointersUsedOnEntryReachablePaths(InterfacePath path, bool readsInterface)
    {
        var layout = new SpirvStageLayout(Module(path));
        if (readsInterface)
        {
            Assert.Equal((0u, 12u), Assert.Single(layout.ActiveBindings()));
            Assert.Equal((0u, 32u, 1u), Assert.Single(layout.ActiveInputs()));
        }
        else
        {
            Assert.Empty(layout.ActiveBindings());
            Assert.Empty(layout.ActiveInputs());
        }
    }

    public enum InterfacePath
    {
        DirectCall,
        Uncalled,
        DisconnectedBlock,
        SelectionMerge,
        LoopContinue,
        LoopMerge,
    }

    [Fact]
    public void AReadOfAnInputBlockReportsItsMemberLocation()
    {
        var layout = new SpirvStageLayout(MemberInputModule());
        Assert.Equal((0u, 32u, 3u), Assert.Single(layout.ActiveInputs()));
    }

    [Fact]
    public void AnInputBlockWithANonzeroComponentRefuses()
    {
        var layout = new SpirvStageLayout(MemberInputModule(component: 1));
        Assert.Throws<NotSupportedException>(() => layout.ActiveInputs());
    }

    internal static byte[] Module(InterfacePath path)
    {
        const uint voidType = 1, floatType = 2, uintType = 3, block = 4, uniformBlock = 5, uniformFloat = 6,
            inputFloat = 7, localFloat = 8, noParameters = 9, zero = 10, resource = 11, input = 12,
            entry = 13, entryLabel = 14, call = 15, deadLabel = 16, deadCall = 17, intermediate = 18,
            intermediateLabel = 19, leafCall = 20, leaf = 21, leafLabel = 22, local = 23, field = 24, load = 25,
            boolType = 26, condition = 27, yes = 28, no = 29, merge = 30, header = 31, body = 32, loopContinue = 33;
        var module = new ModuleWords(34);
        module.Emit(Op.Capability, (uint)SpirvCapability.Shader);
        module.Emit(Op.MemoryModel, 0, 1);
        module.Emit(Op.EntryPoint, (uint)SpirvExecutionModel.Fragment, entry, 0x6e69616d, 0, input);
        const uint originUpperLeft = 7;
        module.Emit(Op.ExecutionMode, entry, originUpperLeft);
        module.Emit(Op.Decorate, input, (uint)SpirvDecoration.Location, 0);
        module.Emit(Op.Decorate, resource, (uint)SpirvDecoration.DescriptorSet, 0);
        module.Emit(Op.Decorate, resource, (uint)SpirvDecoration.Binding, 12);
        module.Emit(Op.Decorate, block, (uint)SpirvDecoration.Block);
        module.Emit(Op.MemberDecorate, block, 0, (uint)SpirvDecoration.Offset, 0);
        module.Emit(Op.TypeVoid, voidType);
        module.Emit(Op.TypeFloat, floatType, 32);
        module.Emit(Op.TypeInt, uintType, 32, 0);
        module.Emit(Op.TypeStruct, block, floatType);
        module.Emit(Op.TypePointer, uniformBlock, (uint)SpirvStorageClass.Uniform, block);
        module.Emit(Op.TypePointer, uniformFloat, (uint)SpirvStorageClass.Uniform, floatType);
        module.Emit(Op.TypePointer, inputFloat, (uint)SpirvStorageClass.Input, floatType);
        module.Emit(Op.TypePointer, localFloat, (uint)SpirvStorageClass.Function, floatType);
        module.Emit(Op.TypeFunction, noParameters, voidType);
        module.Emit(Op.TypeBool, boolType);
        module.Emit(Op.Constant, uintType, zero, 0);
        module.Emit(Op.ConstantTrue, boolType, condition);
        module.Emit(Op.Variable, uniformBlock, resource, (uint)SpirvStorageClass.Uniform);
        module.Emit(Op.Variable, inputFloat, input, (uint)SpirvStorageClass.Input);

        module.Emit(Op.Function, voidType, entry, 0, noParameters);
        module.Emit(Op.Label, entryLabel);
        switch (path)
        {
            case InterfacePath.DirectCall:
                module.Emit(Op.FunctionCall, voidType, call, intermediate);
                module.Emit(Op.Return);
                break;
            case InterfacePath.Uncalled:
                module.Emit(Op.Return);
                break;
            case InterfacePath.DisconnectedBlock:
                module.Emit(Op.Return);
                module.Emit(Op.Label, deadLabel);
                module.Emit(Op.FunctionCall, voidType, deadCall, intermediate);
                module.Emit(Op.Return);
                break;
            case InterfacePath.SelectionMerge:
                module.Emit(Op.SelectionMerge, merge, 0);
                module.Emit(Op.BranchConditional, condition, yes, no);
                module.Emit(Op.Label, yes);
                module.Emit(Op.Return);
                module.Emit(Op.Label, no);
                module.Emit(Op.Return);
                module.Emit(Op.Label, merge);
                module.Emit(Op.FunctionCall, voidType, call, intermediate);
                module.Emit(Op.Return);
                break;
            case InterfacePath.LoopContinue or InterfacePath.LoopMerge:
                module.Emit(Op.Branch, header);
                module.Emit(Op.Label, header);
                module.Emit(Op.LoopMerge, merge, loopContinue, 0);
                module.Emit(Op.Branch, body);
                module.Emit(Op.Label, body);
                module.Emit(Op.Return);
                module.Emit(Op.Label, loopContinue);
                if (path == InterfacePath.LoopContinue)
                    module.Emit(Op.FunctionCall, voidType, call, intermediate);
                module.Emit(Op.Branch, header);
                module.Emit(Op.Label, merge);
                if (path == InterfacePath.LoopMerge)
                    module.Emit(Op.FunctionCall, voidType, call, intermediate);
                module.Emit(Op.Return);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(path));
        }
        module.Emit(Op.FunctionEnd);

        module.Emit(Op.Function, voidType, intermediate, 0, noParameters);
        module.Emit(Op.Label, intermediateLabel);
        module.Emit(Op.FunctionCall, voidType, leafCall, leaf);
        module.Emit(Op.Return);
        module.Emit(Op.FunctionEnd);

        module.Emit(Op.Function, voidType, leaf, 0, noParameters);
        module.Emit(Op.Label, leafLabel);
        module.Emit(Op.Variable, localFloat, local, (uint)SpirvStorageClass.Function);
        module.Emit(Op.AccessChain, uniformFloat, field, resource, zero);
        module.Emit(Op.Load, floatType, load, field);
        module.Emit(Op.CopyMemory, local, input);
        module.Emit(Op.Return);
        module.Emit(Op.FunctionEnd);
        return module.Bytes();
    }

    internal static byte[] MemberInputModule(uint component = 0)
    {
        const uint voidType = 1, floatType = 2, vector = 3, uintType = 4, block = 5, inputBlock = 6,
            inputVector = 7, noParameters = 8, zero = 9, input = 10, entry = 11, label = 12, field = 13, load = 14;
        var module = new ModuleWords(15);
        module.Emit(Op.Capability, (uint)SpirvCapability.Shader);
        module.Emit(Op.MemoryModel, 0, 1);
        module.Emit(Op.EntryPoint, (uint)SpirvExecutionModel.Vertex, entry, 0x6e69616d, 0, input);
        module.Emit(Op.Decorate, block, (uint)SpirvDecoration.Block);
        module.Emit(Op.MemberDecorate, block, 0, (uint)SpirvDecoration.Location, 0);
        if (component != 0)
            module.Emit(Op.MemberDecorate, block, 0, (uint)SpirvDecoration.Component, component);
        module.Emit(Op.TypeVoid, voidType);
        module.Emit(Op.TypeFloat, floatType, 32);
        module.Emit(Op.TypeVector, vector, floatType, 3);
        module.Emit(Op.TypeInt, uintType, 32, 0);
        module.Emit(Op.TypeStruct, block, vector);
        module.Emit(Op.TypePointer, inputBlock, (uint)SpirvStorageClass.Input, block);
        module.Emit(Op.TypePointer, inputVector, (uint)SpirvStorageClass.Input, vector);
        module.Emit(Op.TypeFunction, noParameters, voidType);
        module.Emit(Op.Constant, uintType, zero, 0);
        module.Emit(Op.Variable, inputBlock, input, (uint)SpirvStorageClass.Input);
        module.Emit(Op.Function, voidType, entry, 0, noParameters);
        module.Emit(Op.Label, label);
        module.Emit(Op.AccessChain, inputVector, field, input, zero);
        module.Emit(Op.Load, vector, load, field);
        module.Emit(Op.Return);
        module.Emit(Op.FunctionEnd);
        return module.Bytes();
    }

    sealed class ModuleWords(uint bound)
    {
        readonly List<uint> _words = [0x07230203, 0x00010300, 0, bound, 0];

        internal void Emit(Op opcode, params uint[] operands)
        {
            _words.Add(((uint)operands.Length + 1) << 16 | (uint)opcode);
            _words.AddRange(operands);
        }

        internal byte[] Bytes() => MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_words)).ToArray();
    }
}
