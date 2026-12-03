using System;
using System.Collections.Generic;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

public static partial class ShippedShaderPrograms
{
    /// <summary>Base programs plus every layout-selected lit or destination-preserving visibility variant.</summary>
    public static IEnumerable<ShippedGraphicsProgram> GraphicsPrograms()
    {
        foreach (ShippedGraphicsProgram program in BaseGraphicsPrograms()) yield return program;
        foreach (ShippedGraphicsProgram program in BaseGraphicsPrograms())
        {
            bool lit = program.Name is "Foliage" or "PreparedFoliage" or "PreparedFoliageMotion" or "PreparedFoliageOpaque" or "PreparedFoliageOpaqueMotion"
                or "FoliageOpaque" or "FoliageOpaqueMotion" or "FoliageMotion";
            if (!lit) continue;
            yield return new(program.Name + "Visibility", program.VertexGlsl,
                ShadowVisibilityTargets.Fragment(program.FragmentGlsl,
                    program.Name.Contains("Motion", StringComparison.Ordinal)), program.WaterVolumeBinding);
        }
    }
}
