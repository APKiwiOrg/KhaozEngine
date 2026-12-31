using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// SECTION 8.3's SECOND AND THIRD DEFENCES, device-free, plus the pipeline-layout half of decision V-D5's
    /// content dedup. Work-breakdown row 10 (https://github.com/APKiwiOrg/KhaozEngine/issues/520).
    ///
    /// <para><b>THE LIMIT DECISION V-D4 SPENDS.</b> Every uniform buffer in every layout becomes a
    /// <c>UNIFORM_BUFFER_DYNAMIC</c> descriptor, not only the ones the engine declared dynamic, because the
    /// per-frame ring base has to be applied at bind and the dynamic offset is the only bind-time knob Vulkan
    /// offers on a uniform buffer. That spends <c>maxDescriptorSetUniformBuffersDynamic</c>, whose Vulkan REQUIRED
    /// MINIMUM is 8 across a whole pipeline layout. Beyond that floor nothing about real device values is
    /// verifiable from this repository, so no claim is made here about what lavapipe, NVIDIA or AMD report.</para>
    ///
    /// <para><b>THE SHIPPED-LAYOUT SWEEP IS THE DEFENCE THAT MATTERS</b>, because it is the only one that fires
    /// before anybody runs anything: a layout combination that would break a minimum-spec device fails on the free
    /// Linux leg rather than on a player's machine. It is the same shape
    /// <c>VulkanUniformRingTests.EveryShippedResourceSetShape_KeepsItsBindWindowInsideItsSegment</c> and
    /// <c>D3D11RegisterNumberingTests.AcrossLayouts_TheShippedPipelinesFlattenInArrayOrder</c> use: the shipped
    /// declarations transcribed here with their own source line cited, because reading them off the real
    /// renderers would need a device.</para>
    /// </summary>
    public sealed class VulkanDescriptorLimitTests
    {
        const GpuShaderStages V = GpuShaderStages.Vertex;
        const GpuShaderStages F = GpuShaderStages.Fragment;
        const GpuShaderStages C = GpuShaderStages.Compute;
        const GpuShaderStages VF = GpuShaderStages.Vertex | GpuShaderStages.Fragment;

        static GpuResourceLayoutElement U(string n, GpuShaderStages s, bool dynamic = false)
            => new(n, GpuResourceKind.UniformBuffer, s, dynamic);

        static GpuResourceLayoutElement T(string n, GpuShaderStages s = F)
            => new(n, GpuResourceKind.TextureReadOnly, s);

        static GpuResourceLayoutElement S(string n, GpuShaderStages s = F)
            => new(n, GpuResourceKind.Sampler, s);

        static GpuResourceLayoutElement Ro(string n, GpuShaderStages s)
            => new(n, GpuResourceKind.StructuredBufferReadOnly, s);

        static GpuResourceLayoutElement Rw(string n, GpuShaderStages s)
            => new(n, GpuResourceKind.StructuredBufferReadWrite, s);

        static GpuResourceLayoutElement Img(string n, GpuShaderStages s)
            => new(n, GpuResourceKind.TextureReadWrite, s);

        static GpuResourceLayoutDescription L(params GpuResourceLayoutElement[] elements) => new(elements);

        static GpuResourceLayoutElement[] CarryBindings() =>
            [Ro("CovStaticBuf", C), Ro("CovFrameBuf", C), Rw("CovWorkBuf", C), Rw("CovResultsBuf", C)];

        // Render3D/Rendering/ModelRenderer.MaterialSampling.cs: the model material tail (#1776), appended to the
        // rigid model layout and the skinned fragment layout.
        static GpuResourceLayoutElement[] MaterialTail() =>
            [S("NormalSamp"), S("RoughnessSamp"), T("EmissiveMap"), S("EmissiveSamp"), U("MaterialParams", F)];

        [Theory]
        [InlineData(0)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(16)]
        public void FragmentStorageCapabilityPreservesTheReportedLimit(int reported)
        {
            GpuCapabilities caps = VulkanCapabilityRead.Assemble("device", false, true, GpuSampleCounts.One, 4,
                maxFragmentStorageBuffers: reported);
            Assert.Equal(reported, caps.MaxFragmentStorageBuffers);
        }

        /// <summary>
        /// EVERY SHIPPED <c>CreateResourceLayout</c> SITE, transcribed with its own source line. All but one are in
        /// <c>KhaozEngine.Render2D</c> and <c>KhaozEngine.Render3D</c>, because every other renderer draws through
        /// those two. The one exception is <c>KhaozEngine.Gpu</c>'s <c>GpuScaledCopy</c>, the frame capture
        /// downscale. The count is asserted below rather than restated here, so it cannot go stale.
        /// </summary>
        internal static IReadOnlyDictionary<string, GpuResourceLayoutDescription> ShippedLayouts { get; } =
            new Dictionary<string, GpuResourceLayoutDescription>(StringComparer.Ordinal)
            {
                // Render2D/SpriteBatch.cs:190 and :194. The UBO is at SET 1, which is why "set 0 first" is false
                // in shipped code and why the pipeline grouping below is the load-bearing half of this table.
                ["SpriteBatch.texture"] = L(T("Tex"), S("Samp")),
                ["SpriteBatch.maskedTexture"] = L(T("Tex"), S("Samp"), T("Mask"), S("MaskSamp")),
                ["SpriteBatch.vp"] = L(U("Vp", V, dynamic: true)),
                ["Canvas.rows"] = L(Ro("Instances", VF), U("View", VF), Ro("Fills", VF), Ro("Clips", VF),
                    Ro("Quads", V)),
                ["Canvas.picture"] = L(T("Picture", VF), S("PictureSampler", VF), T("MaskPicture", VF), S("MaskSampler", VF)),

                // Gpu/GpuScaledCopy.cs, the frame capture downscale. Fragment-stage, no uniform buffer.
                ["GpuScaledCopy"] = L(T("Src"), S("Samp")),

                // Render3D/Rendering/BeamRenderer.cs:54
                ["Beam"] = L(AtmosphereBindings.AppendLayout(U("U", VF))),
                // Render3D/Rendering/DepthLineRenderer.cs:36
                ["DepthLine"] = L(U("U", V)),
                // Render3D/Rendering/DistortionRenderer.cs:84
                ["Distortion"] = L(U("Frame", VF), T("DepthTex"), S("Samp")),
                // Render3D/Rendering/GroundDecalRenderer.cs:126
                ["GroundDecal"] = L(AtmosphereBindings.AppendLayout(T("DepthTex"), S("Samp"), U("Frame", F, dynamic: true), T("NormalTex"))),

                // Render3D/Rendering/ModelRenderer.cs:225, :270 and :273
                ["Model"] = L([.. AtmosphereBindings.AppendLayout(U("U", VF), Ro("PointLights", F), Ro("PointLightClusters", F), T("Albedo"),
                    T("NormalMap"), T("RoughnessMap"), S("Sampler"), T("ShadowMap"), S("ShadowSamp"),
                    T("PointShadowMap"), T("PointShadowTransientMap")), T("InteriorCut"), Ro("WaterVolumes", F), T("CausticMap"), S("CausticSampler"),
                    .. MaterialTail()]),
                ["Model.foliageOpaque"] = L([.. AtmosphereBindings.AppendLayout(U("U", VF), Ro("PointLights", F),
                    Ro("PointLightClusters", F), T("ShadowMap"), S("ShadowSamp"), T("PointShadowMap"),
                    T("PointShadowTransientMap")), Ro("WaterVolumes", F), T("CausticMap"), S("CausticSampler")]),
                ["Foliage"] = L(U("Foliage", V, dynamic: true)),
                // ModelRenderer.PreparedFoliage.cs. Shared by colour, temporal, cascade and point passes.
                ["SceneAnchor"] = L(U("SceneAnchor", V)),
                // R-GPU-1 / T8-R1. Opaque prepared cascade depth has zero material bindings before anchor set 3.
                ["FoliageShadow.emptyCutout"] = L(),
                // The shared frame block, fragment-only point lights and per-draw vertex block in binding order.
                // The two uniform buffers retain their relative order from #604.
                ["Model.skinnedMain"] = L([.. AtmosphereBindings.AppendLayout(U("U", VF), Ro("PointLights", F), Ro("PointLightClusters", F),
                    U("VBlock", V, dynamic: true)), Ro("WaterVolumes", F), T("CausticMap"), S("CausticSampler")]),
                ["Model.skinnedFrag"] = L([T("Albedo"), T("NormalMap"), T("RoughnessMap"), S("Sampler"),
                    T("ShadowMap"), S("ShadowSamp"), T("PointShadowMap"), T("PointShadowTransientMap"), .. MaterialTail()]),
                // Render3D/Rendering/SkinnedBonePalette.cs:54. The one shipped layout used by TWO pipelines at
                // DIFFERENT slots since #407: set 2 of the skinned model pair and set 1 of the skinned depth
                // pipeline. A set layout carries no set number, so one declaration really does serve both, and it
                // is what lets one palette upload feed the main pass and every shadow cascade.
                ["SkinnedBonePalette"] = L(U("Palette", V, dynamic: true)),
                ["Coverage.carry"] = L(CarryBindings()),
                ["Coverage.carryTransport"] = L([.. CarryBindings(), Ro("CarryTableBuf", C)]),
                ["Coverage.carryPublish"] = L([.. CarryBindings(), Rw("CovCurrentBuf", C)]),
                ["Coverage.pull"] = L(Ro("CoverageCurrent", V), Ro("CoverageStatic", V),
                    U("CoverageDraw", V, dynamic: true), Ro("CoveragePrevious", V)),
                // Render3D/Rendering/SkinnedMotionPalette.cs, set 3 of the skinned temporal variant: the motion block and
                // this caster's last frame at its dynamic offset. A set carries one dynamic offset, which is the palette's.
                ["Motion.skinned"] = L(U("MotionFrame", V), U("PrevPalette", V, dynamic: true)),
                // Render3D/Rendering/ModelRenderer.Splat.cs:41 and :48. TWO sets since #604: the shared frame
                // block, then everything the material owns. One of the two ground pipelines that put a uniform
                // buffer in BOTH of their sets, and one of the three that spend two uniform buffers in total.
                ["Model.splatFrame"] = L([.. AtmosphereBindings.AppendLayout(U("U", VF), Ro("PointLights", F), Ro("PointLightClusters", F)), Ro("WaterVolumes", F), T("CausticMap"), S("CausticSampler")]),
                ["Model.splatMaterial"] = L(U("SplatParams", F), T("AlbedoArray"), T("NormalArray"), S("Sampler"),
                    T("ShadowMap"), S("ShadowSamp"), T("PointShadowMap"), T("PointShadowTransientMap")),
                // Render3D/Rendering/ModelRenderer.TileGround.cs:47 and :55. The same two-set split since #727,
                // which unfolded the last combined frame+params buffer in the tree. Albedo only, so one array
                // where the splat material layout has two, and the shadow map stays last.
                ["Model.tileGroundFrame"] = L([.. AtmosphereBindings.AppendLayout(U("U", VF), Ro("PointLights", F), Ro("PointLightClusters", F)), Ro("WaterVolumes", F), T("CausticMap"), S("CausticSampler")]),
                ["Model.tileGroundMaterial"] = L(U("TileGroundParams", F), T("AlbedoArray"), S("Sampler"),
                    T("ShadowMap"), S("ShadowSamp"), T("PointShadowMap"), T("PointShadowTransientMap")),
                // Render3D/Rendering/ModelRenderer.TileGround.cs, the relief variant's set 1 (TileGroundRelief): the
                // surface array joins the albedo array in the splat material's order, so the shadow map stays last.
                ["Model.tileGroundReliefMaterial"] = L(U("TileGroundParams", F), T("AlbedoArray"), T("SurfaceArray"),
                    S("Sampler"), T("ShadowMap"), S("ShadowSamp"), T("PointShadowMap"), T("PointShadowTransientMap")),
                // Render3D/Rendering/ModelMotionResources.cs, the rigid temporal variant's set 1: the motion block and
                // the previous transforms, both read by the vertex stage alone.
                ["Motion.rigid"] = L(U("MotionFrame", V), Ro("PreviousInstanceTransforms", V)),
                // Render3D/Rendering/ModelMotionResources.cs, the motion block alone: set 1 of the CPU-skinned variants
                // and set 2 of the foliage and ground variants.
                ["Motion.frame"] = L(U("MotionFrame", V)),

                // Render3D/Rendering/OceanFftProducer.cs:506 and :510, both compute
                ["OceanFft.row"] = L(U("Params", C), Rw("H0Buf", C), Rw("WorkBuf", C)),
                ["OceanFft.col"] = L(U("Params", C), Rw("WorkBuf", C), Rw("FoamBuf", C), Img("OceanMap", C)),

                // Render3D/Rendering/OverlayMeshRenderer.cs:54
                ["OverlayMesh"] = L(U("Draw", V, dynamic: true)),
                ["Silhouette"] = L(U("Draw", VF, dynamic: true)),
                // OverlayRenderer retains the debug layout and appends atmosphere for billboard pipelines only.
                ["Overlay"] = L(U("U", V)),
                ["Billboard"] = L(AtmosphereBindings.AppendLayout(U("U", VF))),
                // Render3D/Rendering/ParticleRenderer.cs:93
                ["Particle"] = L(AtmosphereBindings.AppendLayout(U("Frame", VF), T("DepthTex"), S("Samp"), T("MotionTex"), T("AtlasTex"),
                    S("AtlasSamp"))),

                // Render3D/Rendering/TargetOutlineRenderer.cs and TargetOutlineSkinningStore.cs.
                ["TargetOutline.draw"] = L(U("Draw", VF, dynamic: true)),
                ["TargetOutline.material"] = L(T("Albedo"), S("Samp")),
                ["TargetOutline.palette"] = L(U("Palette", V, dynamic: true)),
                ["TargetOutline.composite"] = L(T("FullCoverage"), T("VisibleCoverage"), T("VisibleDepth"),
                    T("SceneDepth"), S("PointSamp"), S("LinearSamp"), U("Composite", F)),

                // Render3D/Rendering/PixelPostProcess.cs:109 to :125, the nine fullscreen passes. Their T, S and
                // U helpers at :144-146 are all fragment-stage and none is dynamic.
                ["Pixel.pal"] = L(T("Src"), S("Samp"), U("Pal", F)),
                ["Pixel.edge"] = L(T("ColorTex"), T("NormalTex"), T("DepthTex"), S("Samp"), U("Edge", F)),
                // The outline ahead of the temporal resolve: the edge layout with the opaque-only copy after it.
                ["Pixel.temporalEdge"] =
                    L(T("ColorTex"), T("NormalTex"), T("DepthTex"), S("Samp"), U("Edge", F), T("OpaqueTex")),
                ["Pixel.blit"] = L(T("Src"), S("Samp"), U("Final", F)),
                ["Pixel.fxaa"] = L(T("Src"), S("Samp"), U("Fxaa", F)),
                ["Pixel.bright"] = L(T("Src"), S("Samp"), U("Bright", F)),
                ["Pixel.blur"] = L(T("Src"), S("Samp"), U("Blur", F)),
                ["Pixel.composite"] = L(T("Src"), T("Bloom"), S("Samp"), U("Composite", F)),
                ["Pixel.tone"] = L(T("Src"), S("Samp"), U("Tone", F)),
                ["Pixel.toneGrade"] = L(T("Src"), S("Samp"), U("Tone", F), T("Grade")),
                ["Pixel.apply"] = L(T("Src"), T("OffsetTex"), S("Samp"), U("Apply", F)),
                // Render3D/Rendering/TemporalSharpenPass.cs, the RCAS pass PixelPostProcess builds lazily.
                ["TemporalSharpen"] = L(T("Src"), S("Samp"), U("Sharpen", F)),

                // Render3D/Rendering/TemporalResolveRenderer.cs, the resolve and the depth store. Fragment-stage,
                // none dynamic.
                ["Temporal.resolve"] = L(T("SceneColor"), T("OpaqueColor"), T("SceneDepth"), T("MotionTex"),
                    T("PrevDepth"), T("HistoryColor"), T("HistoryConfidence"), S("LinearClamp"), U("Resolve", F),
                    T("KeyShadowVisibility"), T("PreviousKeyShadowVisibility"), U("VisibilityHistory", F)),
                ["Temporal.fullyLitResolve"] = L(T("SceneColor"), T("OpaqueColor"), T("SceneDepth"), T("MotionTex"),
                    T("PrevDepth"), T("HistoryColor"), T("HistoryConfidence"), S("LinearClamp"), U("Resolve", F)),
                ["Temporal.depthStore"] = L(T("SceneDepth"), T("MotionTex"), S("Samp"), U("DepthStore", F)),
                // Render3D/Rendering/TemporalSplitResolve.cs, the split entry point's two passes. Fragment-stage, none
                // dynamic.
                ["Temporal.prepare"] = L(T("SceneColor"), T("OpaqueColor"), T("SceneDepth"), T("MotionTex"),
                    S("LinearClamp"), U("Resolve", F)),
                ["Temporal.accumulate"] = L(T("SceneColor"), T("SceneDepth"), T("MotionTex"), T("PrevDepth"),
                    T("HistoryColor"), T("HistoryConfidence"), T("PreparedColour"), T("PreparedSurface"),
                    T("PreparedExpected"), T("PreparedEdge"), S("LinearClamp"), U("Resolve", F),
                    T("KeyShadowVisibility"), T("PreviousKeyShadowVisibility"), U("VisibilityHistory", F)),
                ["Temporal.fullyLitAccumulate"] = L(T("SceneColor"), T("SceneDepth"), T("MotionTex"), T("PrevDepth"),
                    T("HistoryColor"), T("HistoryConfidence"), T("PreparedColour"), T("PreparedSurface"),
                    T("PreparedExpected"), T("PreparedEdge"), S("LinearClamp"), U("Resolve", F)),
                // Render3D/Rendering/TemporalDebugViewPass.cs, the debug views' immutable mode block at set 1, after
                // the resolve's own layout at set 0.
                ["Temporal.debugMode"] = L(U("DebugView", F)),
                // Render3D/Internal/TemporalDetailPass.cs and TemporalResolveRenderer.cs, the detail history's
                // classification input, the fine store and validity set its resolve and observers read after the
                // resolve's layouts, and the four children the store pass point-loads. Fragment-stage, none dynamic.
                ["Temporal.detailClassify"] = L(T("DetailColor")),
                ["Temporal.detail"] = L(T("DetailColor"), T("DetailClassification")),
                ["Temporal.detailUpdate"] = L(T("Child0"), T("Child1"), T("Child2"), T("Child3"), S("LinearClamp")),
                // Render3D/Rendering/TemporalResolveRenderer.DetailStores.cs, the depth store that also writes visibility.
                ["Temporal.depthVisibilityStore"] = L(T("SceneDepth"), T("MotionTex"), S("Samp"), U("DepthStore", F),
                    T("KeyShadowVisibility")),

                // The face layout behind all seven point-shadow pipelines. Both stages read it: the vertex takes
                // the face matrix and the fragment takes the light position and radius for stored distance.
                ["PointShadow"] = L(U("U", VF, dynamic: true)),
                ["PointShadow.skinnedCaster"] = L(U("Caster", V, dynamic: true)),

                // Render3D/Rendering/ShadowMapRenderer.cs:125 and :141
                ["Shadow"] = L(U("U", V, dynamic: true)),
                ["Shadow.interiorFrame"] = L(U("U", VF, dynamic: true)),
                ["InteriorCut"] = L(T("InteriorCut"), S("Samp")),
                // Render3D/Rendering/FoliageShadowRenderer.cs. Cascade matrices, camera fade matrix and origin.
                ["FoliageShadow"] = L(U("U", V, dynamic: true)),
                ["Shadow.skinned"] = L(U("VBlock", V, dynamic: true)),
                // The per-mesh albedo the cutout depth fragments alpha-test (issue #15), fragment only.
                ["Shadow.cutout"] = L(T("Albedo"), S("Samp")),

                // Render3D/Rendering/AtmosphereRenderer.cs:65-69. All three producers use dense set 0 layouts.
                ["Atmosphere.transmittance"] = L(U("Atmosphere", F)),
                ["Atmosphere.multiScattering"] = L(U("Atmosphere", F), T("AtmoTransmittance"), S("AtmoClampSampler")),
                ["Atmosphere.skyView"] = L(U("Atmosphere", F), T("AtmoTransmittance"), T("AtmoMultiScattering"),
                    S("AtmoClampSampler")),

                // Render3D/Rendering/SkyRenderer.cs:63 and StarfieldRenderer.cs:53
                ["Sky"] = L(AtmosphereBindings.AppendLayout(U("Sky", F))),
                ["Starfield"] = L(U("Starfield", F)),
                ["AO.horizon"] = L(T("DeviceDepth"), T("GeometryNormal"), T("Diffuse"), S("Point"), U("AoFrame", F)),
                ["AO.composite"] = L(T("DeviceDepth"), T("GeometryNormal"), T("Diffuse"), S("Point"), U("AoFrame", F),
                    T("Occlusion")),

                // Render3D/Rendering/TexturedBillboardRenderer.cs:38 and TrailRenderer.cs:53
                ["TexturedBillboard"] = L(AtmosphereBindings.AppendLayout(U("U", VF, dynamic: true), T("Tex"), S("Samp"))),
                ["Trail"] = L(AtmosphereBindings.AppendLayout(U("U", VF))),

                // Render3D/Rendering/TransitionRenderer.cs:66 and :68
                ["Transition.solid"] = L(U("Fill", F)),
                ["Transition.cross"] = L(T("Src"), S("Samp"), U("Params", F)),

                // Render3D/Rendering/MotionVectorsView.cs, the MotionVectors debug view.
                ["MotionVectorsView"] = L(T("Motion"), S("Samp")),

                // Render3D/Rendering/WaterRenderer.Pipelines.cs, shared by all five water programs.
                ["Water"] = L(T("BathyTex", VF), S("BathySamp", VF), T("OceanMap", VF), S("OceanSamp", VF),
                    T("DepthTex"), S("Samp"), U("Water", VF, dynamic: true),
                    U("Atmosphere", F), T("AtmoSkyView"), S("AtmoSkySampler"), T("OpticsTex"), S("OpticsSamp"),
                    T("ColumnShadowAtlas"), S("ColumnShadowSampler"), U("WaterLitFrame", F),
                    T("ColumnSceneColor"), S("ColumnColorSampler")),
                ["BoundedWater"] = L(U("BoundedWaterTransform", VF, dynamic: true),
                    new GpuResourceLayoutElement("BoundedWaterDomain", GpuResourceKind.StructuredBufferReadOnly, F)),

                // The three caustic passes, each with its own uniform slot and only the stages that read it.
                ["WaterCaustics.field"] = L(U("CausticBody", VF, dynamic: true)),
                ["WaterCaustics.subtract"] = L(U("CausticBody", V, dynamic: true)),
                ["WaterCaustics.sheet"] = L(U("CausticBody", V, dynamic: true), T("SurfaceField", V),
                    S("SurfaceFieldSampler", V)),
            };

        /// <summary>
        /// EVERY SHIPPED PIPELINE'S LAYOUT ARRAY, in SLOT order. This is the half that matters, because
        /// <c>maxDescriptorSetUniformBuffersDynamic</c> is a PIPELINE LAYOUT limit rather than a per-set one: one
        /// set with two dynamic uniform buffers is legal everywhere, and a pipeline combining several sets is
        /// where a ceiling is really reached.
        /// <para>
        /// Five shipped families use more than one layout, and FOUR of them spend more than one uniform buffer.
        /// SpriteBatch still splits ONE uniform buffer into one set with pure texture and sampler resources in the
        /// other. The splat and tile-ground pipelines each put a uniform buffer in BOTH their sets (the shared frame
        /// block, then the material's own params beside its textures). The skinned model pair carries THREE across
        /// three sets since #407: the shared frame block and the per-draw header together in set 0, material
        /// textures alone in set 1, the per-caster bone palette in set 2. The skinned depth pipeline carries two,
        /// its light matrix and the very same palette layout, which is what makes one palette upload serve the main
        /// pass and every cascade. The cutout depth pipeline (issue #15) keeps ONE uniform buffer, the cascade light
        /// block, and adds the MASK caster's albedo and sampler as a second set, the SpriteBatch shape.
        /// </para>
        /// </summary>
        internal static IReadOnlyList<(string Pipeline, string[] Slots)> ShippedPipelines { get; } =
        [
            // Render2D/SpriteBatch.cs:214, both the alpha and the additive pipeline through one Describe(blend).
            ("SpriteBatch", ["SpriteBatch.texture", "SpriteBatch.vp"]),
            ("SpriteBatch masked", ["SpriteBatch.maskedTexture", "SpriteBatch.vp"]),
            ("Canvas", ["Canvas.rows", "Canvas.picture"]),

            // Gpu/GpuScaledCopy.cs, the frame capture downscale.
            ("GpuScaledCopy", ["GpuScaledCopy"]),

            // Render3D/Rendering/ModelRenderer.cs:407 and :419. THREE slots since #407 added the shared palette.
            ("ModelRenderer skinned", ["Model.skinnedMain", "Model.skinnedFrag", "SkinnedBonePalette"]),
            ("ModelRenderer skinned dissolve", ["Model.skinnedMain", "Model.skinnedFrag", "SkinnedBonePalette"]),
            ("ModelRenderer skinned motion", ["Model.skinnedMain", "Model.skinnedFrag", "SkinnedBonePalette", "Motion.skinned"]),
            ("ModelRenderer coverage", ["Model.skinnedMain", "Model.skinnedFrag", "Coverage.pull"]),
            ("ModelRenderer coverage motion", ["Model.skinnedMain", "Model.skinnedFrag", "Coverage.pull", "Motion.frame"]),
            ("Coverage cascade", ["Shadow.skinned", "Coverage.pull"]),
            ("Coverage point", ["PointShadow", "PointShadow.skinnedCaster", "Coverage.pull"]),
            ("Coverage carry skin", ["Coverage.carry"]),
            ("Coverage carry transport", ["Coverage.carryTransport"]),
            ("Coverage carry basis", ["Coverage.carry"]),
            ("Coverage carry gather", ["Coverage.carry"]),
            ("Coverage carry publish", ["Coverage.carryPublish"]),
            ("Coverage outline", ["TargetOutline.draw", "TargetOutline.material", "Coverage.pull"]),

            // The rest, alphabetically. Every one is a single-set pipeline except the two ground passes, which
            // carry their own two-slot arrays below since #604 and #727.
            ("AtmosphereRenderer transmittance", ["Atmosphere.transmittance"]),
            ("AtmosphereRenderer multi-scattering", ["Atmosphere.multiScattering"]),
            ("AtmosphereRenderer sky-view", ["Atmosphere.skyView"]),
            ("BeamRenderer", ["Beam"]),
            ("DepthLineRenderer", ["DepthLine"]),
            ("DistortionRenderer", ["Distortion"]),
            ("GroundDecalRenderer", ["GroundDecal"]),
            ("GroundDecalRenderer ambient blob", ["GroundDecal"]),
            ("ModelRenderer", ["Model"]),
            ("ModelRenderer foliage", ["Model", "Foliage"]),
            ("ModelRenderer foliage opaque", ["Model.foliageOpaque", "Foliage"]),
            ("ModelRenderer foliage opaque motion", ["Model.foliageOpaque", "Foliage", "Motion.frame"]),
            ("ModelRenderer foliage motion", ["Model", "Foliage", "Motion.frame"]),
            ("ModelRenderer prepared foliage", ["Model", "Foliage", "SceneAnchor"]),
            ("ModelRenderer prepared foliage opaque", ["Model.foliageOpaque", "Foliage", "SceneAnchor"]),
            ("ModelRenderer prepared foliage opaque motion", ["Model.foliageOpaque", "Foliage", "Motion.frame", "SceneAnchor"]),
            ("ModelRenderer prepared foliage motion", ["Model", "Foliage", "Motion.frame", "SceneAnchor"]),
            ("ModelRenderer dissolve", ["Model"]),
            ("ModelRenderer splat", ["Model.splatFrame", "Model.splatMaterial"]),
            ("ModelRenderer tile ground", ["Model.tileGroundFrame", "Model.tileGroundMaterial"]),
            ("ModelRenderer tile ground relief", ["Model.tileGroundFrame", "Model.tileGroundReliefMaterial"]),
            ("ModelRenderer tile ground relief hex", ["Model.tileGroundFrame", "Model.tileGroundReliefMaterial"]),
            ("ModelRenderer splat motion", ["Model.splatFrame", "Model.splatMaterial", "Motion.frame"]),
            ("ModelRenderer tile ground motion", ["Model.tileGroundFrame", "Model.tileGroundMaterial", "Motion.frame"]),
            ("ModelRenderer tile ground relief motion", ["Model.tileGroundFrame", "Model.tileGroundReliefMaterial", "Motion.frame"]),
            ("ModelRenderer tile ground relief hex motion", ["Model.tileGroundFrame", "Model.tileGroundReliefMaterial", "Motion.frame"]),
            ("ModelRenderer motion", ["Model", "Motion.rigid"]),
            ("ModelRenderer cpu skinned motion", ["Model", "Motion.frame"]),
            ("OceanFftProducer row", ["OceanFft.row"]),
            ("OceanFftProducer col", ["OceanFft.col"]),
            ("OverlayMeshRenderer", ["OverlayMesh"]),
            ("OverlayRenderer", ["Overlay"]),
            ("BillboardRenderer", ["Billboard"]),
            ("SilhouetteRenderer", ["Silhouette", "InteriorCut"]),
            ("ParticleRenderer", ["Particle"]),
            ("TargetOutlineRenderer rigid full", ["TargetOutline.draw", "TargetOutline.material", "InteriorCut"]),
            ("TargetOutlineRenderer rigid visible", ["TargetOutline.draw", "TargetOutline.material", "InteriorCut"]),
            ("TargetOutlineRenderer composite", ["TargetOutline.composite"]),
            ("TargetOutlineRenderer skinned full",
                ["TargetOutline.draw", "TargetOutline.material", "TargetOutline.palette"]),
            ("TargetOutlineRenderer skinned visible",
                ["TargetOutline.draw", "TargetOutline.material", "TargetOutline.palette"]),
            ("PixelPostProcess pal", ["Pixel.pal"]),
            ("PixelPostProcess edge", ["Pixel.edge"]),
            ("PixelPostProcess temporal edge", ["Pixel.temporalEdge"]),
            ("PixelPostProcess blit", ["Pixel.blit"]),
            ("PixelPostProcess fxaa", ["Pixel.fxaa"]),
            ("PixelPostProcess bright", ["Pixel.bright"]),
            ("PixelPostProcess blur", ["Pixel.blur"]),
            ("PixelPostProcess composite", ["Pixel.composite"]),
            ("PixelPostProcess tone", ["Pixel.tone"]),
            ("ColorGradeTonemap", ["Pixel.toneGrade"]),
            ("PixelPostProcess apply", ["Pixel.apply"]),
            ("TemporalSharpenPass", ["TemporalSharpen"]),
            ("TemporalResolveRenderer resolve", ["Temporal.resolve"]),
            ("TemporalResolveRenderer depth store", ["Temporal.depthStore"]),
            ("TemporalResolveRenderer debug view", ["Temporal.resolve", "Temporal.debugMode"]),
            // The count probe binds the resolve's own layout alone, so it adds a pipeline and no layout.
            ("TemporalResolveRenderer count probe", ["Temporal.resolve"]),
            ("TemporalSplitResolve prepare", ["Temporal.prepare"]),
            ("TemporalSplitResolve accumulate", ["Temporal.accumulate"]),
            // TemporalVisibilityPipelinePair selects the compact layout for each certified program.
            ("TemporalResolveRenderer fully lit resolve", ["Temporal.fullyLitResolve"]),
            ("TemporalResolveRenderer fully lit debug view", ["Temporal.fullyLitResolve", "Temporal.debugMode"]),
            ("TemporalResolveRenderer fully lit count probe", ["Temporal.fullyLitResolve"]),
            ("TemporalSplitResolve fully lit accumulate", ["Temporal.fullyLitAccumulate"]),
            ("TemporalSplitResolve accumulate at display size", ["Temporal.accumulate"]),
            ("TemporalSplitResolve fully lit accumulate at display size", ["Temporal.fullyLitAccumulate"]),
            // The detail history adds its own pass pipelines and reuses the resolve layout at set 0. It has one checked
            // program for every certificate state, so it has no fully lit pipeline.
            ("TemporalDetailPass classify", ["Temporal.resolve", "Temporal.detailClassify"]),
            ("TemporalDetailPass classify and store", ["Temporal.resolve", "Temporal.detailClassify"]),
            ("TemporalDetailPass resolve", ["Temporal.resolve", "Temporal.detail"]),
            ("TemporalDetailPass update", ["Temporal.detailUpdate"]),
            ("TemporalResolveRenderer depth visibility store", ["Temporal.depthVisibilityStore"]),
            ("TemporalResolveRenderer detail debug view", ["Temporal.resolve", "Temporal.debugMode", "Temporal.detail"]),
            ("TemporalResolveRenderer detail count probe", ["Temporal.resolve", "Temporal.detail"]),
            // Rigid dissolve pipelines add the shared interior image and sampler, with no extra uniform buffer.
            ("PointShadowRenderer", ["PointShadow"]),
            ("PointShadowRenderer prepared foliage", ["PointShadow", "SceneAnchor"]),
            ("PointShadowRenderer dissolve", ["PointShadow", "InteriorCut"]),
            ("PointShadowRenderer skinned", ["PointShadow", "PointShadow.skinnedCaster", "SkinnedBonePalette"]),
            ("PointShadowRenderer skinned dissolve", ["PointShadow", "PointShadow.skinnedCaster", "SkinnedBonePalette"]),
            ("PointShadowRenderer skinned dissolve inverted", ["PointShadow", "PointShadow.skinnedCaster", "SkinnedBonePalette"]),
            ("FoliageShadowRenderer depth", ["FoliageShadow", "Foliage"]),
            ("FoliageShadowRenderer cutout depth", ["FoliageShadow", "Foliage", "Shadow.cutout"]),
            // Both prepared depth variants retain anchor set 3, with an empty material gap for opaque depth.
            ("FoliageShadowRenderer prepared depth", ["FoliageShadow", "Foliage", "FoliageShadow.emptyCutout", "SceneAnchor"]),
            ("FoliageShadowRenderer prepared cutout depth", ["FoliageShadow", "Foliage", "Shadow.cutout", "SceneAnchor"]),
            ("ShadowMapRenderer depth", ["Shadow"]),
            ("ShadowMapRenderer skinned depth", ["Shadow.skinned", "SkinnedBonePalette"]),
            ("ShadowMapRenderer dissolve depth", ["Shadow.interiorFrame", "InteriorCut"]),
            ("ShadowMapRenderer cutout depth", ["Shadow.interiorFrame", "Shadow.cutout", "InteriorCut"]),
            ("SkyRenderer", ["Sky"]),
            ("StarfieldRenderer", ["Starfield"]),
            ("OpaqueAmbientOcclusion horizon", ["AO.horizon"]),
            ("OpaqueAmbientOcclusion composite", ["AO.composite"]),
            ("TexturedBillboardRenderer", ["TexturedBillboard"]),
            ("TrailRenderer", ["Trail"]),
            ("TransitionRenderer solid", ["Transition.solid"]),
            ("TransitionRenderer cross", ["Transition.cross"]),
            ("MotionVectorsView", ["MotionVectorsView"]),
            ("WaterRenderer", ["Water"]),
            ("WaterRenderer bounded", ["Water", "BoundedWater"]),
            ("WaterCausticRenderer field", ["WaterCaustics.field"]),
            ("WaterCausticRenderer subtract", ["WaterCaustics.subtract"]),
            ("WaterCausticRenderer sheet", ["WaterCaustics.sheet"]),
        ];

        /// <summary>
        /// 8.3's SECOND DEFENCE: every pipeline the shipped renderers declare spends at most
        /// <see cref="VulkanDescriptorLimits.SpecRequiredMinimum"/> dynamic uniform descriptors, so a
        /// minimum-spec device can run all of them.
        /// </summary>
        [Fact]
        public void EveryShippedPipeline_StaysWithinTheRequiredMinimumDynamicUniformBuffers()
        {
            Assert.Equal(89, ShippedLayouts.Count);
            Assert.Equal(116, ShippedPipelines.Count);
            Assert.Equal(ShippedPipelines.Count,
                ShippedPipelines.Select(p => p.Pipeline).Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(ShippedLayouts.Keys.Order(StringComparer.Ordinal),
                ShippedPipelines.SelectMany(p => p.Slots).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

            foreach ((string pipeline, string[] slots) in ShippedPipelines)
            {
                int dynamicUniforms = slots.Sum(
                    slot => VulkanDescriptorPolicy.DynamicUniformCount(ShippedLayouts[slot]));

                Assert.True(dynamicUniforms <= VulkanDescriptorLimits.SpecRequiredMinimum,
                    $"{pipeline} spends {dynamicUniforms} dynamic uniform buffer descriptors across "
                    + $"{slots.Length} sets, above Vulkan's required minimum of "
                    + $"{VulkanDescriptorLimits.SpecRequiredMinimum} for "
                    + "maxDescriptorSetUniformBuffersDynamic. Every uniform buffer in every layout is a dynamic "
                    + "one on this backend (decision V-D4), so this is the pipeline's uniform buffer count rather "
                    + "than its declared-dynamic count, and a pipeline over the floor cannot be created on a "
                    + "minimum-spec device at all.");
            }
        }

        [Fact]
        public void EveryLitPipelineUsesThreeFragmentStorageBuffers()
        {
            var lit = ShippedPipelines.Where(p => p.Pipeline.StartsWith("ModelRenderer", StringComparison.Ordinal)).ToArray();
            Assert.NotEmpty(lit);
            foreach (var pipeline in lit)
            {
                int count = pipeline.Slots.Sum(slot => ShippedLayouts[slot].Elements.Count(e =>
                    e.Kind == GpuResourceKind.StructuredBufferReadOnly && (e.Stages & F) != 0));
                Assert.True(count == 3, $"{pipeline.Pipeline} must bind point lights, point-light clusters and water, got {count}.");
            }
        }

        /// <summary>
        /// AND THE HEADROOM IS PINNED so a change to it is visible rather than silent. Every shipped pipeline spent
        /// exactly ONE until <see href="https://github.com/APKiwiOrg/KhaozEngine/issues/604">#604</see>, which was
        /// the engine's own one-uniform-buffer-per-pipeline convention (the retired Veldrid Metal backend's
        /// numbering, documented in <c>ModelRenderer</c>, <c>WaterRenderer</c> and <c>GroundDecalRenderer</c>)
        /// arriving here as seven descriptors of headroom. The splat pipeline raised it to TWO when its frame and
        /// material uniforms were split across its two sets, and the skinned and tile-ground pipelines joined it
        /// there at #604 and #727. <see href="https://github.com/APKiwiOrg/KhaozEngine/issues/407">#407</see> then
        /// raised it to THREE, on the skinned model pair alone: the shared frame block and the per-draw header in
        /// set 0 plus the per-caster bone palette in a set of its own. The skinned DEPTH pipeline took the same
        /// palette and sits at two with the other three. The skinned temporal variant raised it to FIVE: the frame
        /// block, the per-draw header and the palette as before, then the motion block and the last-frame palette at
        /// set 3. Atmosphere adds the sixth in set 0. The material params block (#1776) adds the seventh in the
        /// skinned fragment set, leaving one descriptor of headroom. Later material factors join that same block, so it
        /// is spent once.
        /// <para>
        /// RAISING THIS NUMBER IS FINE UP TO <see cref="VulkanDescriptorLimits.SpecRequiredMinimum"/>. Update it
        /// with the pipeline that raised it. This is a per-PIPELINE-LAYOUT sum over EVERY uniform buffer, so both
        /// a pipeline whose several sets each carry one and a pipeline with two in a single set move it.
        /// </para>
        /// </summary>
        [Fact]
        public void TheHeaviestShippedPipeline_SpendsSevenDynamicUniformDescriptors()
        {
            int heaviest = ShippedPipelines.Max(
                p => p.Slots.Sum(slot => VulkanDescriptorPolicy.DynamicUniformCount(ShippedLayouts[slot])));

            Assert.Equal(7, heaviest);
            Assert.True(heaviest < VulkanDescriptorLimits.SpecRequiredMinimum,
                "the heaviest shipped pipeline is at the spec floor, so the next uniform buffer added to it cannot "
                + "be created on a minimum-spec device at all.");
        }

        /// <summary>
        /// AND EVERY SHIPPED LAYOUT MAPS, which is what stops the table above from silently passing on a
        /// description this backend would refuse. A declared-dynamic structured buffer or texture would throw
        /// here rather than at whatever the first renderer to be constructed happened to be.
        /// </summary>
        [Fact]
        public void EveryShippedLayout_MapsToDescriptorTypesThisBackendCanProduce()
        {
            foreach ((string site, GpuResourceLayoutDescription description) in ShippedLayouts)
            {
                VulkanDescriptorBinding[] bindings = VulkanDescriptorPolicy.BindingsFor(description);

                Assert.All(bindings, binding => Assert.Contains(binding.Type,
                    new[]
                    {
                        VulkanDescriptorType.UniformBufferDynamic, VulkanDescriptorType.StorageBuffer,
                        VulkanDescriptorType.SampledImage, VulkanDescriptorType.StorageImage,
                        VulkanDescriptorType.Sampler,
                    }));

                // R-GPU-1 / T8-R1. Only opaque prepared depth carries an intentionally empty material gap.
                if (site == "FoliageShadow.emptyCutout") Assert.Empty(bindings);
                else Assert.NotEmpty(bindings);
            }
        }

        /// <summary>
        /// 8.3's THIRD DEFENCE: pipeline-layout creation counts the dynamic uniform descriptors and refuses above
        /// the device's actual limit, with a message naming the limit and the count.
        /// </summary>
        [Fact]
        public void APipelineLayoutOverTheDevicesLimit_IsRefusedByName()
        {
            var api = new FakeVulkanDescriptorApi();
            var cache = new VulkanPipelineLayoutCache(api, maxDynamicUniformBuffers: 2);

            VulkanDescriptorLimitException ex = Assert.Throws<VulkanDescriptorLimitException>(
                () => cache.GetOrCreate([1, 2, 3], dynamicUniformCount: 3));

            Assert.IsAssignableFrom<NotSupportedException>(ex);
            Assert.Equal(VulkanDescriptorLimitRefusal.DynamicUniformLimitExceeded, ex.Reason);
            Assert.Equal("maxDescriptorSetUniformBuffersDynamic", ex.LimitName);
            Assert.Equal(3, ex.RequestedCount);
            Assert.Equal(2u, ex.Limit);
            Assert.Equal(3, ex.SetLayoutCount);
            Assert.Equal(0, api.PipelineLayoutCreateCount);

            // AND ON EVERY REQUEST, not only the first: the check runs before the dedup lookup, so a layout over
            // the limit cannot be created once and then handed back forever.
            Assert.Throws<VulkanDescriptorLimitException>(() => cache.GetOrCreate([1, 2, 3], 3));

            Assert.Equal(2u, cache.MaxDynamicUniformBuffers);
            Assert.NotEqual(0UL, cache.GetOrCreate([1, 2], dynamicUniformCount: 2));
        }

        /// <summary>
        /// A DEVICE WHOSE LIMIT WAS NEVER READ DEGRADES TO VULKAN'S REQUIRED MINIMUM rather than to zero, which
        /// is the same reading <see cref="VulkanRingStride.AlignmentFor"/> gives an unread alignment. A device
        /// reporting a genuine 0 fails the support probe long before a pipeline layout is created.
        /// </summary>
        [Fact]
        public void AnUnreadLimit_DegradesToTheSpecFloor()
        {
            Assert.Equal(VulkanDescriptorLimits.SpecRequiredMinimum, VulkanDescriptorLimits.EffectiveLimit(0));
            Assert.Equal(64u, VulkanDescriptorLimits.EffectiveLimit(64));

            VulkanDescriptorLimits.RequirePipelineWithinLimit(8, reportedLimit: 0, setLayoutCount: 1);
            Assert.Throws<VulkanDescriptorLimitException>(
                () => VulkanDescriptorLimits.RequirePipelineWithinLimit(9, 0, 1));
        }

        /// <summary>
        /// THE SPEC FLOOR IS THE SAME CONSTANT THE SUPPORT PROBE GATES ON, referenced rather than restated so the
        /// probe's bar and this sweep's bar cannot drift apart.
        /// </summary>
        [Fact]
        public void TheSpecFloor_IsTheProbesOwnConstant()
            => Assert.Equal(VulkanDeviceRequirements.RequiredDynamicUniformBuffers,
                VulkanDescriptorLimits.SpecRequiredMinimum);

        /// <summary>
        /// TWO PIPELINES OVER THE SAME SET LAYOUTS SHARE ONE <c>VkPipelineLayout</c> (V-D5), which is what makes
        /// two pipelines built from separately created but identically shaped layouts compatible for their whole
        /// array by identity. Slot ORDER is part of the key, because a pipeline layout is exactly its set layout
        /// array.
        /// </summary>
        [Fact]
        public void PipelineLayouts_AreContentDeduplicatedAndOrderSensitive()
        {
            var api = new FakeVulkanDescriptorApi();
            var cache = new VulkanPipelineLayoutCache(api, 8);

            ulong first = cache.GetOrCreate([10, 20], 1);
            ulong same = cache.GetOrCreate([10, 20], 1);
            ulong reordered = cache.GetOrCreate([20, 10], 1);
            ulong shorter = cache.GetOrCreate([10], 1);

            Assert.Equal(first, same);
            Assert.NotEqual(first, reordered);
            Assert.NotEqual(first, shorter);

            Assert.Equal(3, api.PipelineLayoutCreateCount);
            Assert.Equal(3, cache.DistinctPipelineLayoutCount);
            Assert.Equal(4, cache.RequestCount);

            Assert.Equal(3, cache.DestroyAll());
            Assert.Empty(api.Live);
        }

        /// <summary>
        /// AND THE ENGINE-TYPED ENTRY POINT SUMS THE COUNT AND THE HANDLES FROM ONE PLACE, so the number the
        /// limit is measured against and the array the layout is built from cannot disagree. That is the entry
        /// point row 13 (https://github.com/APKiwiOrg/KhaozEngine/issues/523) calls.
        /// </summary>
        [Fact]
        public void ThePipelineEntryPoint_SumsTheDynamicUniformsOfItsOwnLayouts()
        {
            var api = new FakeVulkanDescriptorApi();
            var setLayouts = new VulkanDescriptorSetLayoutCache(api);
            var cache = new VulkanPipelineLayoutCache(api, maxDynamicUniformBuffers: 5);

            using var main = new VulkanResourceLayout(setLayouts, ShippedLayouts["Model.skinnedMain"]);
            using var fragment = new VulkanResourceLayout(setLayouts, ShippedLayouts["Model.skinnedFrag"]);
            using var palette = new VulkanResourceLayout(setLayouts, ShippedLayouts["SkinnedBonePalette"]);
            using var extra = new VulkanResourceLayout(setLayouts, ShippedLayouts["Sky"]);

            // The shipped skinned pipeline has frame, per-draw and atmosphere uniforms in its first set, the
            // material params block in its second, and the shared bone palette in its third. It fits a limit of 5
            // exactly.
            ulong skinned = cache.GetOrCreate(new[] { main, fragment, palette });
            Assert.Equal(new ulong[] { main.SetLayout, fragment.SetLayout, palette.SetLayout },
                api.PipelineLayouts[skinned]);

            // A fourth set carrying sky and atmosphere uniform buffers takes it over the same limit.
            Assert.Throws<VulkanDescriptorLimitException>(
                () => cache.GetOrCreate(new[] { main, fragment, palette, extra }));
        }
    }
}
