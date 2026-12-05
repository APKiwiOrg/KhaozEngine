using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class CoverageGraphicsProgramTests
{
    public static TheoryData<string, string> Programs
    {
        get
        {
            var programs = new TheoryData<string, string>();
            foreach (var (id, variant, _) in BundledRender3DFragmentKeys.CoverageKeys())
                programs.Add(id, variant);
            return programs;
        }
    }

    [Theory, MemberData(nameof(Programs))]
    public void Compiled_coverage_graphics_use_precise_vertices(string id, string variant)
        => Assert.True(Render3DShaderBundle.Get(id, variant).VertexPreciseMath);
}
