using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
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
        public void InteriorShadowPairs()
        {
            foreach (var (vertex, fragment, _) in KhaozEngine.Tests.Render3D.InteriorCutShadowTests.RigidPairs())
                ShaderValidation.ValidatePair(vertex, fragment, "InteriorShadow");
        }

        [Fact]
        public void Model()
            => ShaderValidation.ValidatePair(ShaderSources.ModelVert, ShaderSources.ModelFrag, "Model");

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
        public void ShadowDepth()
            => ShaderValidation.ValidatePair(ShaderSources.ShadowDepthVert, ShaderSources.ShadowDepthFrag, "ShadowDepth");

        // The dissolve-aware depth pair (issue #287). Worth its own fact for the HLSL cross-compile specifically:
        // it declares the model pass's full 0..13 vertex-input set and sinks every unread one, which is what keeps
        // FXC/WARP from miscompiling a holed signature (see the ShaderSources.Shadow.cs note).
        [Fact]
        public void ShadowDepthDissolve()
            => ShaderValidation.ValidatePair(ShaderSources.ShadowDepthDissolveVert, ShaderSources.ShadowDepthDissolveFrag, "ShadowDepthDissolve");

        [Fact]
        public void Line()
            => ShaderValidation.ValidatePair(ShaderSources.LineVert, ShaderSources.LineFrag, "Line");

        [Fact]
        public void Billboard()
            => ShaderValidation.ValidatePair(ShaderSources.BillboardVert, ShaderSources.BillboardFrag, "Billboard");

        [Fact]
        public void TexturedBillboard()
            => ShaderValidation.ValidatePair(ShaderSources.BillboardVert, ShaderSources.TexturedBillboardFrag, "TexturedBillboard");

        [Fact]
        public void Particle()
            => ShaderValidation.ValidatePair(ShaderSources.ParticleVert, ShaderSources.ParticleFrag, "Particle");

        [Fact]
        public void Distortion()
            => ShaderValidation.ValidatePair(ShaderSources.DistortionVert, ShaderSources.DistortionFrag, "Distortion");

        [Fact]
        public void Trail()
            => ShaderValidation.ValidatePair(ShaderSources.TrailVert, ShaderSources.TrailFrag, "Trail");

        [Fact]
        public void Beam()
            => ShaderValidation.ValidatePair(ShaderSources.BeamVert, ShaderSources.BeamFrag, "Beam");

        [Fact]
        public void OverlayUnlit()
            => ShaderValidation.ValidatePair(ShaderSources.OverlayUnlitVert, ShaderSources.OverlayUnlitFrag, "OverlayUnlit");

        [Fact]
        public void Decal()
            => ShaderValidation.ValidatePair(ShaderSources.DecalVert, ShaderSources.DecalFrag, "Decal");

        [Fact]
        public void Sky()
            => ShaderValidation.ValidatePair(ShaderSources.SkyVert, ShaderSources.SkyFrag, "Sky");

        [Fact]
        public void Sky_SolarClippingMirrorsCpuHorizonCosine()
        {
            Assert.Contains("float planetRatio = Atmo.Planet.x / cameraRadius;", ShaderSources.AtmosphereSkyConsumersGlsl);
            Assert.Contains("float horizonCosine = -sqrt(max(0.0, 1.0 - planetRatio * planetRatio));",
                ShaderSources.AtmosphereSkyConsumersGlsl);
            Assert.Contains("edge <= 0.0 || d.y <= horizonCosine", ShaderSources.AtmosphereSkyConsumersGlsl);
            Assert.DoesNotContain("AtmoPlanetOccludes", ShaderSources.AtmosphereSkyConsumersGlsl);
        }

        [Fact]
        public void Sky_ReflectsDenseUsedAtmosphereSuffix()
        {
            var pair = SpirvCrossCompile.GlslPairToHlsl(ShaderSources.SkyVert, ShaderSources.SkyFrag);
            var elements = Assert.Single(pair.Reflection.ResourceLayouts).Elements;
            var layout = AtmosphereBindings.AppendLayout(
                new GpuResourceLayoutElement("Sky", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment));
            Assert.Equal(4, elements.Length);
            Assert.Equal(layout.Select(e => e.Kind), elements.Select(e => e.Kind));
            Assert.All(elements, e => Assert.Equal(GpuShaderStages.Fragment, e.Stages));
            var metal = MetalShaderBuild.Pair(ShaderSources.SkyVert, ShaderSources.SkyFrag, null, "Sky");
            metal.Table.RequireLayoutShape(new[] { new GpuResourceLayoutDescription(layout) }, "Sky");
        }

        [Fact]
        public void AtmosphereTransmittance()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.AtmosphereTransmittanceFrag, "AtmosphereTransmittance");

        [Fact]
        public void AtmosphereMultiScattering()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.AtmosphereMultiScatteringFrag, "AtmosphereMultiScattering");

        [Fact]
        public void AtmosphereSkyView()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.AtmosphereSkyViewFrag, "AtmosphereSkyView");

        [Fact]
        public void Starfield()
            => ShaderValidation.ValidatePair(ShaderSources.StarfieldVert, ShaderSources.StarfieldFrag, "Starfield");

        [Fact]
        public void Water()
            => ShaderValidation.ValidatePair(ShaderSources.WaterVert, ShaderSources.WaterFrag, "Water");

        [Fact]
        public void PostPalette()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.PaletteFrag, "PostPalette");

        [Fact]
        public void PostEdge()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.EdgeFrag, "PostEdge");

        [Fact]
        public void PostTemporalEdge()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.TemporalEdgeFrag,
                "PostTemporalEdge");

        [Fact]
        public void PostFxaa()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.FxaaFrag, "PostFxaa");

        [Fact]
        public void Tonemap()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.TonemapFrag, "Tonemap");

        [Fact]
        public void PostDistortionApply()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.DistortionApplyFrag, "PostDistortionApply");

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
        public void PostBloomBright()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.BloomBrightFrag, "PostBloomBright");

        [Fact]
        public void PostBloomBlur()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.BloomBlurFrag, "PostBloomBlur");

        [Fact]
        public void PostBloomComposite()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.BloomCompositeFrag, "PostBloomComposite");

        [Fact]
        public void TransitionSolid()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.TransitionSolidFrag, "TransitionSolid");

        [Fact]
        public void TransitionCrossfade()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.TransitionCrossfadeFrag, "TransitionCrossfade");

        [Fact]
        public void MotionVectorsView()
            => ShaderValidation.ValidatePair(ShaderSources.FullscreenVert, ShaderSources.MotionVectorsViewFrag, "MotionVectorsView");

        [Fact]
        public void ModelDissolve()
            => ShaderValidation.ValidatePair(ShaderSources.ModelVert, ShaderSources.ModelDissolveFrag, "ModelDissolve");

        [Fact]
        public void SkinnedModel()
            => ShaderValidation.ValidatePair(ShaderSources.SkinnedModelVert, ShaderSources.SkinnedModelFrag, "SkinnedModel");

        [Fact]
        public void SkinnedModelDissolve()
            => ShaderValidation.ValidatePair(ShaderSources.SkinnedModelVert, ShaderSources.SkinnedModelDissolveFrag, "SkinnedModelDissolve");

        // The rigid temporal variant: ModelVert plus the motion block, a vertex-stage structured buffer and
        // the motion slot at location 15.
        [Fact]
        public void ModelMotion()
            => ShaderValidation.ValidatePair(ShaderSources.ModelMotionVert, ShaderSources.ModelMotionFrag, "ModelMotion");

        [Fact]
        public void SkinnedModelMotion()
            => ShaderValidation.ValidatePair(ShaderSources.SkinnedModelMotionVert, ShaderSources.SkinnedModelMotionFrag, "SkinnedModelMotion");

        [Fact]
        public void SkinnedModelDissolveMotion()
            => ShaderValidation.ValidatePair(ShaderSources.SkinnedModelMotionVert, ShaderSources.SkinnedModelDissolveMotionFrag, "SkinnedModelDissolveMotion");

        [Fact]
        public void ModelCpuSkinnedMotion()
            => ShaderValidation.ValidatePair(ShaderSources.ModelCpuSkinnedMotionVert, ShaderSources.ModelMotionFrag, "ModelCpuSkinnedMotion");

        [Fact]
        public void ModelCpuSkinnedDissolveMotion()
            => ShaderValidation.ValidatePair(ShaderSources.ModelCpuSkinnedMotionVert, ShaderSources.ModelDissolveMotionFrag, "ModelCpuSkinnedDissolveMotion");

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

        // The transparent passes' temporal variants: each base fragment plus a zero fourth output its blend discards.
        [Fact]
        public void TexturedBillboardMotion()
            => ShaderValidation.ValidatePair(ShaderSources.BillboardVert, ShaderSources.TexturedBillboardMotionFrag, "TexturedBillboardMotion");

        [Fact]
        public void BeamMotion()
            => ShaderValidation.ValidatePair(ShaderSources.BeamVert, ShaderSources.BeamMotionFrag, "BeamMotion");

        [Fact]
        public void TrailMotion()
            => ShaderValidation.ValidatePair(ShaderSources.TrailVert, ShaderSources.TrailMotionFrag, "TrailMotion");

        [Fact]
        public void OverlayMeshMotion()
            => ShaderValidation.ValidatePair(ShaderSources.OverlayUnlitVert, ShaderSources.OverlayUnlitMotionFrag, "OverlayMeshMotion");

        [Fact]
        public void SilhouetteMotion()
            => ShaderValidation.ValidatePair(ShaderSources.SilhouetteVert, ShaderSources.SilhouetteMotionFrag, "SilhouetteMotion");

        [Fact]
        public void SkinnedShadowDepth()
            => ShaderValidation.ValidatePair(ShaderSources.SkinnedShadowDepthVert, ShaderSources.ShadowDepthFrag, "SkinnedShadowDepth");

        // The dissolve-aware skinned depth vertex (issue #387), paired with its uncut skinned fragment.
        [Fact]
        public void SkinnedShadowDepthDissolve()
            => ShaderValidation.ValidatePair(ShaderSources.SkinnedShadowDepthDissolveVert, ShaderSources.SkinnedShadowDepthDissolveFrag, "SkinnedShadowDepthDissolve");

        // The alpha-cutout depth pair and its inverted-dither sibling (issue #15): the only depth fragments that
        // sample a texture, at set 1.
        [Fact]
        public void ShadowDepthCutout()
            => ShaderValidation.ValidatePair(ShaderSources.ShadowDepthCutoutVert, ShaderSources.ShadowDepthCutoutFrag, "ShadowDepthCutout");

        [Fact]
        public void ShadowDepthCutoutInverted()
            => ShaderValidation.ValidatePair(ShaderSources.ShadowDepthCutoutVert, ShaderSources.ShadowDepthCutoutInvertedFrag, "ShadowDepthCutoutInverted");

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
