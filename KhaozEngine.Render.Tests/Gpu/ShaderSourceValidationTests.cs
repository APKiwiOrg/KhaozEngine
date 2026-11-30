using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Validates shipped GLSL graphics shader pairs and rejection cases without a GPU device.</summary>
    public sealed class ShaderSourceValidationTests
    {
        [Fact]
        public void InteriorHighlightPairs()
        {
            foreach (string fragment in new[] { ShaderSources.TargetOutlineRigidFullMaskFrag, ShaderSources.TargetOutlineRigidVisibleMaskFrag })
                ShaderValidation.ValidatePair(ShaderSources.TargetOutlineMaskVert, fragment, "RigidOutline");
            foreach (string fragment in new[] { ShaderSources.TargetOutlineFullMaskFrag, ShaderSources.TargetOutlineVisibleMaskFrag })
                ShaderValidation.ValidatePair(ShaderSources.TargetOutlineSkinnedMaskVert, fragment, "SkinnedOutline");
            ShaderValidation.ValidatePair(ShaderSources.SilhouetteVert, ShaderSources.SilhouetteFrag, "Silhouette");
            ShaderValidation.ValidatePair(ShaderSources.SilhouetteVert, ShaderSources.SilhouetteMotionFrag, "SilhouetteMotion");
        }

        [Fact]
        public void Foliage()
            => ShaderValidation.ValidatePair(ShaderSources.FoliageVert, ShaderSources.ModelFrag, "Foliage");

        [Fact]
        public void Splat()
            => ShaderValidation.ValidatePair(ShaderSources.SplatVert, ShaderSources.SplatFrag, "Splat");

        // The tile-world ground pass (tile-world design section 7.5): one albedo array, four corner material
        // slots per triangle. Same gap-free-interpolant shape as the splat pair it sits beside, and since #727
        // the same two-set split as well: the shared frame block at set 0, the material's own params at set 1.
        [Fact]
        public void TileGround()
            => ShaderValidation.ValidatePair(ShaderSources.TileGroundVert, ShaderSources.TileGroundFrag, "TileGround");

        // Its relief variant: the plain vertex shader with the relief fragment (TileGroundRelief), a second array
        // and a larger params block at set 1, built once a relief material loads.
        [Fact]
        public void TileGroundRelief()
            => ShaderValidation.ValidatePair(ShaderSources.TileGroundVert, ShaderSources.TileGroundReliefFrag, "TileGroundRelief");

        // The same relief fragment with hex-tiling compiled in, its own program so the plain relief one never holds its registers.
        [Fact]
        public void TileGroundReliefHex()
            => ShaderValidation.ValidatePair(ShaderSources.TileGroundVert, ShaderSources.TileGroundReliefHexFrag, "TileGroundReliefHex");

        [Fact]
        public void LegacyAtmosphereSolarClippingMirrorsCpuHorizonCosine()
        {
            Assert.Contains("float planetRatio = Atmo.Planet.x / cameraRadius;", ShaderSources.AtmosphereSkyConsumersGlsl);
            Assert.Contains("float horizonCosine = -sqrt(max(0.0, 1.0 - planetRatio * planetRatio));",
                ShaderSources.AtmosphereSkyConsumersGlsl);
            Assert.Contains("edge <= 0.0 || d.y <= horizonCosine", ShaderSources.AtmosphereSkyConsumersGlsl);
            Assert.DoesNotContain("AtmoPlanetOccludes", ShaderSources.AtmosphereSkyConsumersGlsl);
        }

        [Fact]
        public void LegacyGlsl_Water()
            => ShaderValidation.ValidatePair(FrozenWaterShaders.SurfaceVertex, FrozenWaterShaders.SurfaceFragment, "Water");

        [Fact]
        public void PostTemporalSharpen()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.TemporalSharpenFrag,
                "PostTemporalSharpen");

        [Fact]
        public void TemporalResolve()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.TemporalResolveFrag, "TemporalResolve");

        [Fact]
        public void TemporalDepthStore()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.TemporalDepthStoreFrag, "TemporalDepthStore");

        [Fact]
        public void TemporalDebugView()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.TemporalDebugFrag,
                "TemporalDebugView");

        [Fact]
        public void TemporalCountProbe()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.TemporalProbeFrag,
                "TemporalCountProbe");

        [Fact]
        public void TemporalPrepare()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.TemporalPrepareFrag,
                "TemporalPrepare");

        [Fact]
        public void TemporalAccumulate()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.TemporalAccumulateFrag,
                "TemporalAccumulate");

        [Fact]
        public void FoliageMotion()
            => ShaderValidation.ValidatePair(ShaderSources.FoliageMotionVert, ShaderSources.ModelMotionFrag, "FoliageMotion");

        [Fact]
        public void SplatMotion()
            => ShaderValidation.ValidatePair(ShaderSources.SplatMotionVert, ShaderSources.SplatMotionFrag, "SplatMotion");

        [Fact]
        public void TileGroundMotion()
            => ShaderValidation.ValidatePair(ShaderSources.TileGroundMotionVert, ShaderSources.TileGroundMotionFrag, "TileGroundMotion");

        [Fact]
        public void TileGroundReliefMotion()
            => ShaderValidation.ValidatePair(ShaderSources.TileGroundMotionVert, ShaderSources.TileGroundReliefMotionFrag, "TileGroundReliefMotion");

        [Fact]
        public void TileGroundReliefHexMotion()
            => ShaderValidation.ValidatePair(ShaderSources.TileGroundMotionVert, ShaderSources.TileGroundReliefHexMotionFrag, "TileGroundReliefHexMotion");

        [Fact]
        public void SilhouetteMotion()
            => ShaderValidation.ValidatePair(ShaderSources.SilhouetteVert, ShaderSources.SilhouetteMotionFrag, "SilhouetteMotion");

        [Fact]
        public void BrokenSourceThrows()
        {
            // A deliberate GLSL syntax error (undeclared identifier, missing type) must fail validation, proving the
            // validator actually compiles the sources rather than waving them through.
            const string brokenVert = @"#version 450
void main() { gl_Position = notAThing * 2.0; }";
            const string brokenFrag = @"#version 450
layout(location=0) out vec4 oColor;
void main() { oColor = vec4(1.0); }";

            Assert.Throws<ShaderValidationException>(
                () => ShaderValidation.ValidatePair(brokenVert, brokenFrag, "Broken"));
        }
    }
}
