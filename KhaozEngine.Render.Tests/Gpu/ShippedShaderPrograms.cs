using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>One shipped graphics program: the vertex and fragment GLSL a renderer hands to
    /// <c>CreateShadersFromSpirv</c>.</summary>
    /// <param name="Name">A stable name for the program, used as the hash-table key.</param>
    /// <param name="VertexGlsl">The vertex source.</param>
    /// <param name="FragmentGlsl">The fragment source.</param>
    /// <param name="WaterVolumeBinding">Set 0 binding for lit receivers, also checked after shader optimization.</param>
    public readonly record struct ShippedGraphicsProgram(string Name, string VertexGlsl, string FragmentGlsl,
        int? WaterVolumeBinding = null);

    /// <summary>Distinct shipped GLSL sources used by the hash and binding-table checks.</summary>
    public static partial class ShippedShaderPrograms
    {
        /// <summary>Every distinct shipped vertex and fragment pair.</summary>
        static IEnumerable<ShippedGraphicsProgram> BaseGraphicsPrograms()
        {
            // Render3D model and terrain.
            yield return new("Foliage", ShaderSources.FoliageVert, ShaderSources.ModelFrag, 15);
            yield return new("PreparedFoliage", ShaderSources.PreparedFoliage(ShaderSources.FoliageVert, 2), ShaderSources.ModelFrag, 15);
            yield return new("PreparedFoliageOpaque", ShaderSources.PreparedFoliage(ShaderSources.FoliageVert, 2), ShaderSources.FoliageOpaqueFrag, 10);
            yield return new("PreparedFoliageOpaqueMotion", ShaderSources.PreparedFoliage(ShaderSources.FoliageMotionVert, 3), ShaderSources.FoliageOpaqueMotionFrag, 10);
            yield return new("PreparedFoliageMotion", ShaderSources.PreparedFoliage(ShaderSources.FoliageMotionVert, 3), ShaderSources.ModelMotionFrag, 15);
            // R-GPU-1 / T8-R1. Both depth programs keep anchor set 3. Opaque has an empty set 2 in the resource catalog.
            yield return new("PreparedFoliageDepth", ShaderSources.PreparedFoliage(ShaderSources.FoliageDepthVert, 3), ShaderSources.ShadowDepthFrag);
            yield return new("PreparedFoliageDepthCutout", ShaderSources.PreparedFoliage(ShaderSources.FoliageDepthVert, 3), ShaderSources.FoliageDepthCutoutFrag);
            yield return new("PreparedFoliagePoint", ShaderSources.PreparedPointFoliageVert, ShaderSources.PointShadowRigidFrag);
            yield return new("FoliageOpaque", ShaderSources.FoliageVert, ShaderSources.FoliageOpaqueFrag, 10);

            // Temporal variants (TEMPORAL-FOUNDATIONS-DESIGN section 3). Built only against a model target that carries
            // the motion attachment. VulkanShippedVertexLayoutTests builds one to capture them.
            yield return new("FoliageMotion", ShaderSources.FoliageMotionVert, ShaderSources.ModelMotionFrag, 15);
            yield return new("FoliageOpaqueMotion", ShaderSources.FoliageMotionVert, ShaderSources.FoliageOpaqueMotionFrag, 10);

            yield return new("FoliageDepth", ShaderSources.FoliageDepthVert, ShaderSources.ShadowDepthFrag);
            yield return new("FoliageDepthCutout", ShaderSources.FoliageDepthVert, ShaderSources.FoliageDepthCutoutFrag);
        }
    }
}
