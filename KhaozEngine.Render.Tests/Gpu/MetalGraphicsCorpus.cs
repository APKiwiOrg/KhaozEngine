using System.Collections.Generic;
using KhaozEngine.Gpu.Metal.Internal;

namespace KhaozEngine.Tests.Gpu;

internal static class MetalGraphicsCorpus
{
    internal static IEnumerable<(string Name, MetalMslProgram Program)> CurrentPrograms()
    {
        foreach (var (assembly, program) in ShippedShaderBundles.GraphicsEntries())
            yield return ($"{assembly}/{program.Id}/{program.Variant}", MetalBundledProgram.Msl(program));
    }
}
