using System.Runtime.InteropServices;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public partial class UboLayoutTests
{
    [Theory]
    [InlineData("water.caustic-field", true)]
    [InlineData("water.caustic-subtract", false)]
    [InlineData("water.caustic-sheet", false)]
    public void CausticBodyMatchesItsBundledStages(string id, bool fragmentReadsBody)
    {
        const int bytes = 192;
        Assert.Equal(bytes, Marshal.SizeOf<WaterCausticUniforms>());
        Assert.Equal(256u, WaterCausticRenderer.SlotBytes);
        (string Name, uint Offset, nuint Size)[] members =
        [
            ("CausticWindow", 0, 16), ("CausticAtlas", 16, 16), ("CausticRect", 32, 16),
            ("SunTravel", 48, 16), ("StillRay", 64, 16), ("WaveParams", 80, 16),
            ("DetailParams", 96, 16), ("SwellParams", 112, 16), ("SwellShape", 128, 16),
            ("RippleSpectrum", 144, 16), ("FootprintParams", 160, 16), ("RenderOrigin", 176, 16),
        ];
        var program = Render3DShaderBundle.Get(id);
        BackgroundUboLayoutTests.VerifyUniformBlock<WaterCausticUniforms>(
            program.Vertex.Spirv.Span, 0, bytes, members);
        if (fragmentReadsBody)
            BackgroundUboLayoutTests.VerifyUniformBlock<WaterCausticUniforms>(
                program.Fragment.Spirv.Span, 0, bytes, members);
    }
}
