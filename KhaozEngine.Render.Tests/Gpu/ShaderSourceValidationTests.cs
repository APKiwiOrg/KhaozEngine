using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Validates shipped GLSL graphics shader pairs and rejection cases without a GPU device.</summary>
    public sealed class ShaderSourceValidationTests
    {
        [Fact]
        public void PreparedFoliage()
            => ShaderValidation.ValidatePair(ShaderSources.PreparedFoliage(ShaderSources.FoliageVert, 2),
                ShaderSources.ModelFrag, "PreparedFoliage");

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
        public void PreparedFoliageMotion()
            => ShaderValidation.ValidatePair(ShaderSources.PreparedFoliage(ShaderSources.FoliageMotionVert, 3),
                ShaderSources.ModelMotionFrag, "PreparedFoliageMotion");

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
