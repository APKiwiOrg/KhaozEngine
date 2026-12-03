using System.Collections.Generic;
using KhaozEngine.Gpu.Metal.Internal;

namespace KhaozEngine.Tests.Gpu;

internal static class MetalGraphicsCorpus
{
    internal static IEnumerable<(string Name, MetalMslProgram Program)> CurrentPrograms()
    {
        foreach (var program in ShippedShaderPrograms.GraphicsPrograms())
            yield return (program.Name, MetalShaderBuild.Pair(program.VertexGlsl, program.FragmentGlsl, null, program.Name));

        foreach (var program in TemporalDxbcCapture.ProductionPrograms())
            yield return ($"{program.Id}/{program.Variant}", MetalBundledProgram.Msl(program));
    }
}
