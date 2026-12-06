using System.Runtime.InteropServices;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class AmbientOcclusionUboLayoutTests
{
    [Theory]
    [InlineData("ao.horizon")]
    [InlineData("ao.composite")]
    public void FrameBlockMatchesTheHostMatricesAndVectorLanes(string id)
    {
        const int bytes = 160;
        Assert.Equal(bytes, Marshal.SizeOf<OpaqueAmbientOcclusion.Uniforms>());
        Assert.Equal((uint)bytes, OpaqueAmbientOcclusion.UniformBytes);
        BackgroundUboLayoutTests.UniformMember[] members =
        [
            new("InverseProjection", 0, 64, Columns: 4),
            new("View", 64, 64, Columns: 4),
            new("ProjectionScale", 128, 16),
            new("Params", 144, 16),
        ];
        foreach (var member in members)
            Assert.Equal(member.Offset, (uint)Marshal.OffsetOf<OpaqueAmbientOcclusion.Uniforms>(member.Name));

        var layout = new SpirvStageLayout(Render3DShaderBundle.Get(id).Fragment.Spirv.Span);
        var frame = Assert.Single(layout.UniformBlocks());
        Assert.Equal((0u, 4u), (frame.Set, frame.Binding));
        BackgroundUboLayoutTests.VerifyMembers(layout, frame.Type, bytes, members);
    }
}
