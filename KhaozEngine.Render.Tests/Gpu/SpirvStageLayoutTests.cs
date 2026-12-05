using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Xunit;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Gpu;

public sealed class SpirvStageLayoutTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void TheInterfaceOnlyIncludesPointersUsedOnEntryReachablePaths(bool called, bool callInDeadBlock)
    {
        var layout = new SpirvStageLayout(Module(called, callInDeadBlock));
        if (called)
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

    static byte[] Module(bool called, bool callInDeadBlock)
    {
        const uint voidType = 1, floatType = 2, uintType = 3, block = 4, uniformBlock = 5, uniformFloat = 6,
            inputFloat = 7, localFloat = 8, noParameters = 9, zero = 10, resource = 11, input = 12,
            entry = 13, entryLabel = 14, call = 15, deadLabel = 16, deadCall = 17, intermediate = 18,
            intermediateLabel = 19, leafCall = 20, leaf = 21, leafLabel = 22, local = 23, field = 24, load = 25;
        List<uint> words = [0x07230203, 0x00010300, 0, 26, 0];
        Emit(Op.Capability, (uint)SpirvCapability.Shader);
        Emit(Op.MemoryModel, 0, 1);
        Emit(Op.EntryPoint, (uint)SpirvExecutionModel.Fragment, entry, 0x6e69616d, 0, input);
        const uint originUpperLeft = 7;
        Emit(Op.ExecutionMode, entry, originUpperLeft);
        Emit(Op.Decorate, input, (uint)SpirvDecoration.Location, 0);
        Emit(Op.Decorate, resource, (uint)SpirvDecoration.DescriptorSet, 0);
        Emit(Op.Decorate, resource, (uint)SpirvDecoration.Binding, 12);
        Emit(Op.Decorate, block, (uint)SpirvDecoration.Block);
        Emit(Op.MemberDecorate, block, 0, (uint)SpirvDecoration.Offset, 0);
        Emit(Op.TypeVoid, voidType);
        Emit(Op.TypeFloat, floatType, 32);
        Emit(Op.TypeInt, uintType, 32, 0);
        Emit(Op.TypeStruct, block, floatType);
        Emit(Op.TypePointer, uniformBlock, (uint)SpirvStorageClass.Uniform, block);
        Emit(Op.TypePointer, uniformFloat, (uint)SpirvStorageClass.Uniform, floatType);
        Emit(Op.TypePointer, inputFloat, (uint)SpirvStorageClass.Input, floatType);
        Emit(Op.TypePointer, localFloat, (uint)SpirvStorageClass.Function, floatType);
        Emit(Op.TypeFunction, noParameters, voidType);
        Emit(Op.Constant, uintType, zero, 0);
        Emit(Op.Variable, uniformBlock, resource, (uint)SpirvStorageClass.Uniform);
        Emit(Op.Variable, inputFloat, input, (uint)SpirvStorageClass.Input);

        Emit(Op.Function, voidType, entry, 0, noParameters);
        Emit(Op.Label, entryLabel);
        if (called)
            Emit(Op.FunctionCall, voidType, call, intermediate);
        Emit(Op.Return);
        if (callInDeadBlock)
        {
            Emit(Op.Label, deadLabel);
            Emit(Op.FunctionCall, voidType, deadCall, intermediate);
            Emit(Op.Return);
        }
        Emit(Op.FunctionEnd);

        Emit(Op.Function, voidType, intermediate, 0, noParameters);
        Emit(Op.Label, intermediateLabel);
        Emit(Op.FunctionCall, voidType, leafCall, leaf);
        Emit(Op.Return);
        Emit(Op.FunctionEnd);

        Emit(Op.Function, voidType, leaf, 0, noParameters);
        Emit(Op.Label, leafLabel);
        Emit(Op.Variable, localFloat, local, (uint)SpirvStorageClass.Function);
        Emit(Op.AccessChain, uniformFloat, field, resource, zero);
        Emit(Op.Load, floatType, load, field);
        Emit(Op.CopyMemory, local, input);
        Emit(Op.Return);
        Emit(Op.FunctionEnd);
        return MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(words)).ToArray();

        void Emit(Op opcode, params uint[] operands)
        {
            words.Add(((uint)operands.Length + 1) << 16 | (uint)opcode);
            words.AddRange(operands);
        }
    }
}
