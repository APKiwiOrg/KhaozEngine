using System;
using System.Runtime.InteropServices;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Silk.NET.SPIRV;
using Silk.NET.SPIRV.Cross;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class AmbientOcclusionUboLayoutTests
{
    [Theory]
    [InlineData("ao.horizon")]
    [InlineData("ao.composite")]
    public unsafe void FrameBlockMatchesTheHostMatricesAndVectorLanes(string id)
    {
        const int bytes = 160;
        Assert.Equal(bytes, Marshal.SizeOf<OpaqueAmbientOcclusion.Uniforms>());
        Assert.Equal((uint)bytes, OpaqueAmbientOcclusion.UniformBytes);
        (string Name, uint Offset, uint Columns, nuint Size)[] members =
        [
            ("InverseProjection", 0, 4, 64),
            ("View", 64, 4, 64),
            ("ProjectionScale", 128, 1, 16),
            ("Params", 144, 1, 16),
        ];

        var spirv = Render3DShaderBundle.Get(id).Fragment.Spirv.Span;
        using var cross = Cross.GetApi();
        Context* context;
        Assert.Equal(Result.Success, cross.ContextCreate(&context));
        try
        {
            ParsedIr* ir;
            fixed (byte* data = spirv)
                Assert.Equal(Result.Success, cross.ContextParseSpirv(context, (uint*)data, (nuint)(spirv.Length / 4), &ir));
            Compiler* compiler;
            Assert.Equal(Result.Success, cross.ContextCreateCompiler(context, Backend.None, ir, CaptureMode.TakeOwnership, &compiler));
            Resources* resources;
            Assert.Equal(Result.Success, cross.CompilerCreateShaderResources(compiler, &resources));
            ReflectedResource* uniforms;
            nuint count;
            Assert.Equal(Result.Success, cross.ResourcesGetResourceListForType(resources, ResourceType.UniformBuffer, &uniforms, &count));
            Assert.Equal(1u, count);
            var frame = uniforms[0];
            Assert.Equal(0u, cross.CompilerGetDecoration(compiler, frame.Id, Decoration.DescriptorSet));
            Assert.Equal(4u, cross.CompilerGetDecoration(compiler, frame.Id, Decoration.Binding));
            uint block = frame.BaseTypeId;
            CrossType* type = cross.CompilerGetTypeHandle(compiler, block);
            nuint size;
            Assert.Equal(Result.Success, cross.CompilerGetDeclaredStructSize(compiler, type, &size));
            Assert.Equal((nuint)bytes, size);
            Assert.Equal((uint)members.Length, cross.TypeGetNumMemberTypes(type));
            for (uint i = 0; i < members.Length; i++)
            {
                var member = members[i];
                Assert.Equal(member.Name, cross.CompilerGetMemberNameS(compiler, block, i));
                Assert.Equal(member.Offset, (uint)Marshal.OffsetOf<OpaqueAmbientOcclusion.Uniforms>(member.Name));
                uint offset;
                Assert.Equal(Result.Success, cross.CompilerTypeStructMemberOffset(compiler, type, i, &offset));
                Assert.Equal(member.Offset, offset);
                nuint memberSize;
                Assert.Equal(Result.Success, cross.CompilerGetDeclaredStructMemberSize(compiler, type, i, &memberSize));
                Assert.Equal(member.Size, memberSize);
                CrossType* memberType = cross.CompilerGetTypeHandle(compiler, cross.TypeGetMemberType(type, i));
                Assert.Equal(Basetype.FP32, cross.TypeGetBasetype(memberType));
                Assert.Equal(4u, cross.TypeGetVectorSize(memberType));
                Assert.Equal(member.Columns, cross.TypeGetColumns(memberType));
                Assert.Equal(0u, cross.TypeGetNumArrayDimensions(memberType));
                if (member.Columns == 1) continue;
                uint stride;
                Assert.Equal(Result.Success, cross.CompilerTypeStructMemberMatrixStride(compiler, type, i, &stride));
                Assert.Equal(16u, stride);
                // Slang lowers the column-major host convention to transposed SPIR-V matrix operations.
                Assert.NotEqual(0, cross.CompilerHasMemberDecoration(compiler, block, i, Decoration.RowMajor));
            }
        }
        finally
        {
            cross.ContextDestroy(context);
        }
    }
}
