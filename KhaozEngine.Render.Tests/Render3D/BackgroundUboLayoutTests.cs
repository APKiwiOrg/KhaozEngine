using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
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

    internal static void VerifyUniformBlock(ReadOnlySpan<byte> spirv, uint set, uint binding, int bytes,
        params UniformMember[] members)
    {
        var layout = new SpirvStageLayout(spirv);
        uint block = Assert.Single(layout.UniformBlocks(), item => item.Set == set && item.Binding == binding).Type;
        VerifyMembers(layout, block, bytes, members);
    }

    internal static void VerifyMembers(SpirvStageLayout layout, uint block, int bytes, UniformMember[] members)
    {
        uint[] types = layout.MemberTypes(block);
        Assert.Equal(members.Length, types.Length);
        uint end = 0;
        for (uint i = 0; i < types.Length; i++)
        {
            var member = members[i];
            Assert.Equal(member.Name, layout.MemberName(block, i));
            uint offset = layout.MemberOffset(block, i);
            Assert.Equal(member.Offset, offset);

            var actual = layout.MemberLayout(block, i, types[i], unwrapArray: member.ArrayLength > 0);
            Assert.Equal(member.Size, (nuint)actual.Size);
            Assert.Equal((32u, 4u, member.Columns, member.ArrayLength),
                (actual.FloatBits, actual.Components, actual.Columns, actual.ArrayLength));
            if (member.ArrayLength > 0)
                Assert.Equal(16u * member.Columns, actual.ArrayStride);
            if (member.Columns > 1)
            {
                Assert.Equal(16u, actual.MatrixStride);
                Assert.True(actual.RowMajor);
            }
            end = Math.Max(end, offset + actual.Size);
        }
        Assert.Equal((uint)bytes, end);
    }
}
