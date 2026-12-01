using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Silk.NET.SPIRV;
using Silk.NET.SPIRV.Cross;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class BackgroundUboLayoutTests
{
    [Fact]
    public void SkyUbo_MatchesTheBundledFragmentBlock()
        => VerifyUniformBlock<SkyRenderer.SkyUbo>("sky.background", 608, SkyRenderer.UboBytes,
            ("Horizon", 0, 16), ("Zenith", 16, 16), ("Res", 32, 16), ("Ground", 48, 16),
            ("HorizonRay", 64, 16), ("HorizonUp", 80, 16), ("DiscColor", 96, 128),
            ("DiscPlace", 224, 128), ("DiscHalo", 352, 128), ("DiscDirection", 480, 128));

    internal static void VerifyUniformBlock<T>(string id, int bytes, uint bufferBytes,
        params (string Name, uint Offset, nuint Size)[] members) where T : struct
    {
        Assert.Equal(bytes, Marshal.SizeOf<T>());
        Assert.Equal(bytes, (int)bufferBytes);
        VerifyUniformBlock<T>(Render3DShaderBundle.Get(id).Fragment.Spirv.Span, 0, bytes, members);
    }

    internal static void VerifyUniformBlock<T>(ReadOnlySpan<byte> spirv, uint binding, int bytes,
        params (string Name, uint Offset, nuint Size)[] members) where T : struct
    {
        var layout = members.Select(member =>
        {
            Assert.Equal(member.Offset, (uint)Marshal.OffsetOf<T>(member.Name));
            bool matrix = typeof(T).GetField(member.Name)?.FieldType == typeof(Matrix4x4);
            uint arrayLength = !matrix && member.Size > 16 ? (uint)(member.Size / 16) : 0;
            return new UniformMember(member.Name, member.Offset, member.Size, arrayLength, matrix ? 4u : 1u);
        }).ToArray();
        VerifyUniformBlock(spirv, binding, bytes, layout);
    }

    internal readonly record struct UniformMember(string Name, uint Offset, nuint Size, uint ArrayLength = 0, uint Columns = 1);

    internal static void VerifyUniformBlock(ReadOnlySpan<byte> spirv, uint binding, int bytes,
        params UniformMember[] members) => VerifyUniformBlock(spirv, 0, binding, bytes, members);

    internal static unsafe void VerifyUniformBlock(ReadOnlySpan<byte> spirv, uint set, uint binding, int bytes,
        params UniformMember[] members)
    {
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
            uint block = 0;
            foreach (var uniform in new ReadOnlySpan<ReflectedResource>(uniforms, (int)count))
            {
                if (cross.CompilerGetDecoration(compiler, uniform.Id, Decoration.DescriptorSet) != set
                    || cross.CompilerGetDecoration(compiler, uniform.Id, Decoration.Binding) != binding) continue;
                Assert.Equal(0u, block);
                block = uniform.BaseTypeId;
            }
            Assert.NotEqual(0u, block);
            CrossType* type = cross.CompilerGetTypeHandle(compiler, block);
            nuint size;
            Assert.Equal(Result.Success, cross.CompilerGetDeclaredStructSize(compiler, type, &size));
            Assert.Equal((nuint)bytes, size);
            Assert.Equal((uint)members.Length, cross.TypeGetNumMemberTypes(type));
            for (uint i = 0; i < members.Length; i++)
            {
                var member = members[i];
                Assert.Equal(member.Name, cross.CompilerGetMemberNameS(compiler, block, i));
                uint offset;
                Assert.Equal(Result.Success, cross.CompilerTypeStructMemberOffset(compiler, type, i, &offset));
                Assert.Equal(member.Offset, offset);
                nuint memberSize;
                Assert.Equal(Result.Success, cross.CompilerGetDeclaredStructMemberSize(compiler, type, i, &memberSize));
                Assert.Equal(member.Size, memberSize);
                CrossType* memberType = cross.CompilerGetTypeHandle(compiler, cross.TypeGetMemberType(type, i));
                CrossType* owner = type;
                uint index = i;
                if (member.ArrayLength > 0)
                {
                    // Slang can wrap a std140 array in a single-member struct.
                    if (cross.TypeGetBasetype(memberType) == Basetype.Struct)
                    {
                        Assert.Equal(1u, cross.TypeGetNumMemberTypes(memberType));
                        uint wrappedOffset;
                        Assert.Equal(Result.Success, cross.CompilerTypeStructMemberOffset(compiler, memberType, 0, &wrappedOffset));
                        Assert.Equal(0u, wrappedOffset);
                        owner = memberType;
                        index = 0;
                        memberType = cross.CompilerGetTypeHandle(compiler, cross.TypeGetMemberType(owner, index));
                    }
                    Assert.Equal(1u, cross.TypeGetNumArrayDimensions(memberType));
                    Assert.Equal(member.ArrayLength, cross.TypeGetArrayDimension(memberType, 0));
                    uint stride;
                    Assert.Equal(Result.Success, cross.CompilerTypeStructMemberArrayStride(compiler, owner, index, &stride));
                    Assert.Equal(16u * member.Columns, stride);
                }
                else
                    Assert.Equal(0u, cross.TypeGetNumArrayDimensions(memberType));

                if (member.Columns > 1)
                {
                    uint stride;
                    Assert.Equal(Result.Success, cross.CompilerTypeStructMemberMatrixStride(compiler, owner, index, &stride));
                    Assert.Equal(16u, stride);
                    Assert.NotEqual(0, cross.CompilerHasMemberDecoration(compiler, cross.TypeGetBaseTypeId(owner), index, Decoration.RowMajor));
                }
                Assert.Equal(Basetype.FP32, cross.TypeGetBasetype(memberType));
                Assert.Equal(4u, cross.TypeGetVectorSize(memberType));
                Assert.Equal(member.Columns, cross.TypeGetColumns(memberType));
            }
        }
        finally
        {
            cross.ContextDestroy(context);
        }
    }
}
