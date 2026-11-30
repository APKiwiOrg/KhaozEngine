using System;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Render3D
{
    /// <summary>Verifies that the legacy model fragment uses the shared GLSL lighting block.</summary>
    public sealed class LightingCompositionTests
    {
        const string SharedFunctionSignature =
            "void computeLighting(texture2D pointAtlas, texture2D pointTransientAtlas, sampler pointSamp,";
        const string SharedFunctionCall =
            "computeLighting(PointShadowMap, PointShadowTransientMap, ShadowSamp, N, vWorldPos, specStrength, specExp, keyShadow, diffuse, specColor);";

        static int CountOccurrences(string haystack, string needle)
        {
            int count = 0, i = 0;
            while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { count++; i += needle.Length; }
            return count;
        }

        [Fact]
        public void ModelFrag_ContainsSharedLightingDefinition_ExactlyOnce()
        {
            // Composition sanity: the shared block is spliced in verbatim, so the definition appears once. More than
            // one means someone re-inlined a copy (the hand-duplication this refactor exists to prevent); zero means
            // the splice was dropped. Other half: ShaderSources.LightingCommonGlsl / ModelFrag composition.
            Assert.Equal(1, CountOccurrences(ShaderSources.ModelFrag, SharedFunctionSignature));
        }

        [Fact]
        public void ModelFrag_InvokesSharedLighting()
        {
            // The definition being present is not enough; the fragment must actually call it (a dropped call would
            // leave diffuse/specColor undefined and lighting off).
            Assert.Contains(SharedFunctionCall, ShaderSources.ModelFrag, StringComparison.Ordinal);
        }

        [Fact]
        public void ModelFrag_DerivesSpecExponentFromPerInstanceParams()
        {
            // ModelFrag keeps deriving the exponent from its per-instance shininess (vSpecParams.y); this is the
            // other side of the intentional divergence and must not drift into the terrain constants.
            Assert.Contains("mix(vSpecParams.y, 8.0, rough)", ShaderSources.ModelFrag, StringComparison.Ordinal);
        }
    }
}
