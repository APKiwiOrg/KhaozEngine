using System;
using System.Collections.Generic;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

public static partial class ShippedShaderPrograms
{
    /// <summary>Shipped GLSL graphics pairs and their layout-selected variants.</summary>
    public static IEnumerable<ShippedGraphicsProgram> GraphicsPrograms()
    {
        foreach (ShippedGraphicsProgram program in BaseGraphicsPrograms())
        {
            yield return program;
            if (program.Name.StartsWith("Temporal", StringComparison.Ordinal)
                && program.FragmentGlsl.Contains("bool visibilityReleased = ", StringComparison.Ordinal))
                yield return new(program.Name + "FullyLit", program.VertexGlsl,
                    TemporalVisibilityPrograms.WithoutDecision(program.FragmentGlsl));
        }
        foreach (ShippedGraphicsProgram program in TemporalDetailPrograms()) yield return program;
    }
}
