using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// DECISION V-S8: the <c>set</c> and <c>binding</c> numbers the shipped GLSL declares are the INDICES the
    /// backend binds at. Section 12.2 of <c>docs/design/VULKAN-NATIVE-BACKEND-DESIGN-2026-08-05.md</c>,
    /// work-breakdown row 16 (https://github.com/APKiwiOrg/KhaozEngine/issues/526).
    ///
    /// <para><b>WHY THIS IS WORTH A TEST WHEN THE NUMBERING IS INHERITED RATHER THAN INVENTED.</b> The Direct3D 11
    /// backend had to invent a register scheme and then prove the CPU side and the emitted HLSL agreed. Vulkan has
    /// no such freedom: the sources already say <c>layout(set = N, binding = M)</c>, and the backend's whole job is
    /// to make N the layout's index in the pipeline's layout array and M the element's index in that layout. That
    /// leaves no arithmetic to get wrong and exactly one thing: whether the two arrays are in the order the shaders
    /// assume. Get that wrong and everything compiles, every descriptor writes, every draw issues, and every pixel
    /// is wrong.</para>
    ///
    /// <para><b>ONE SHIPPED CASE MAKES IT WORTH DOING RATHER THAN ASSUMING.</b> <c>SpriteBatch</c> declares its
    /// uniform block at <c>set = 1</c> with its texture and sampler at <c>set = 0</c>, so "the UBO set comes first"
    /// is FALSE in shipped code, and a layout array reordered by a well-meaning refactor would be caught by nothing
    /// else in the net.</para>
    ///
    /// <para><b>IT READS THE REAL SOURCES.</b> The declarations are parsed out of the shipped GLSL constants
    /// themselves rather than transcribed, so a shader edit that moves a binding cannot pass by agreeing with a
    /// copy of itself, and a compiled program's bindings are read from the binding table its bundle embeds. The
    /// other side, the pipeline layout arrays, IS transcribed, in
    /// <see cref="VulkanDescriptorLimitTests.ShippedLayouts"/> and
    /// <see cref="VulkanDescriptorLimitTests.ShippedPipelines"/>, because reading it off the real renderers needs a
    /// device. One transcribed side and one real side is what makes the comparison mean something.</para>
    ///
    /// <para><b>NAMES ARE DELIBERATELY NOT COMPARED.</b> The GLSL's declared name and the layout element's name
    /// disagree in shipped code (the model fragment's <c>sampler Samp</c> is declared <c>"Sampler"</c> in its
    /// layout), and Vulkan binds by NUMBER: names are not in the set-layout content key either, for the same
    /// reason. What is compared is the index grid and the resource KIND at each index, which is what a
    /// misordered array actually breaks.</para>
    /// </summary>
    public sealed class VulkanShaderBindingTableTests
    {
        /// <summary>
        /// EVERY SHIPPED PROGRAM AND THE PIPELINE IT IS BUILT INTO, which is the join the two halves need: the
        /// catalog names programs by their SOURCES and the limit table names pipelines by their RENDERER. Several
        /// programs share one pipeline shape, which is why this is a many-to-one map rather than a zip.
        /// </summary>
        static readonly IReadOnlyDictionary<string, string> ProgramPipelines =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["PostTemporalSharpen"] = "TemporalSharpenPass",


                ["TemporalResolve"] = "TemporalResolveRenderer resolve",
                ["TemporalDepthStore"] = "TemporalResolveRenderer depth store",
                ["TemporalDebugView"] = "TemporalResolveRenderer debug view",
                ["TemporalCountProbe"] = "TemporalResolveRenderer count probe",
                ["TemporalPrepare"] = "TemporalSplitResolve prepare",
                ["TemporalAccumulate"] = "TemporalSplitResolve accumulate",
                // The half-precision programs bind exactly as their full-precision twins.
                ["TemporalResolveHalf"] = "TemporalResolveRenderer resolve",
                ["TemporalAccumulateHalf"] = "TemporalSplitResolve accumulate",
                ["TemporalDebugViewHalf"] = "TemporalResolveRenderer debug view",
                ["TemporalCountProbeHalf"] = "TemporalResolveRenderer count probe",
                // The second pass at the display's own size binds exactly as the upscaling one.
                ["TemporalAccumulateAtDisplaySize"] = "TemporalSplitResolve accumulate at display size",
                ["TemporalAccumulateAtDisplaySizeHalf"] = "TemporalSplitResolve accumulate at display size",
                // Certified programs omit the visibility resources from their compact layouts.
                ["TemporalResolveFullyLit"] = "TemporalResolveRenderer fully lit resolve",
                ["TemporalResolveHalfFullyLit"] = "TemporalResolveRenderer fully lit resolve",
                ["TemporalDebugViewFullyLit"] = "TemporalResolveRenderer fully lit debug view",
                ["TemporalDebugViewHalfFullyLit"] = "TemporalResolveRenderer fully lit debug view",
                ["TemporalCountProbeFullyLit"] = "TemporalResolveRenderer fully lit count probe",
                ["TemporalCountProbeHalfFullyLit"] = "TemporalResolveRenderer fully lit count probe",
                ["TemporalAccumulateFullyLit"] = "TemporalSplitResolve fully lit accumulate",
                ["TemporalAccumulateHalfFullyLit"] = "TemporalSplitResolve fully lit accumulate",
                ["TemporalAccumulateAtDisplaySizeFullyLit"] = "TemporalSplitResolve fully lit accumulate at display size",
                ["TemporalAccumulateAtDisplaySizeHalfFullyLit"] = "TemporalSplitResolve fully lit accumulate at display size",
                // The detail history's programs, both precisions binding alike.
                ["TemporalDetailClassify"] = "TemporalDetailPass classify",
                ["TemporalDetailClassifyHalf"] = "TemporalDetailPass classify",
                ["TemporalDetailClassifyStore"] = "TemporalDetailPass classify and store",
                ["TemporalDetailClassifyStoreHalf"] = "TemporalDetailPass classify and store",
                ["TemporalDepthVisibilityStore"] = "TemporalResolveRenderer depth visibility store",
                ["TemporalDetailResolve"] = "TemporalDetailPass resolve",
                ["TemporalDetailResolveHalf"] = "TemporalDetailPass resolve",
                ["TemporalDetailUpdate"] = "TemporalDetailPass update",
                ["TemporalDetailDebug"] = "TemporalResolveRenderer detail debug view",
                ["TemporalDetailDebugHalf"] = "TemporalResolveRenderer detail debug view",
                ["TemporalDetailProbe"] = "TemporalResolveRenderer detail count probe",
                ["TemporalDetailProbeHalf"] = "TemporalResolveRenderer detail count probe",
            };

        static readonly IReadOnlyDictionary<string, ShippedGraphicsProgram> GraphicsByName =
            HistoricalTemporalVisibilityPrograms.GraphicsPrograms().ToDictionary(p => p.Name, StringComparer.Ordinal);

        /// <summary>
        /// EVERY DECLARED <c>(set, binding)</c> IS A REAL INDEX PAIR, and the kind at it matches. This is the
        /// assertion the decision asks for: N indexes the pipeline's layout array and M indexes that layout's
        /// element array.
        /// </summary>
        [Theory]
        [MemberData(nameof(GraphicsPrograms))]
        public void EveryShippedGraphicsProgram_DeclaresSetAndBindingAtTheArrayIndices(string name)
        {
            ShippedGraphicsProgram program = GraphicsByName[name];
            var problems = new List<string>();
            string[] slots = SlotsOf(program.Name, problems);
            Assert.NotEmpty(slots);
            Declaration[] declarations = Parse(program.VertexGlsl).Concat(Parse(program.FragmentGlsl)).ToArray();
            Assert.NotEmpty(declarations);
            foreach (Declaration d in declarations) Check(program.Name, slots, d, problems);
            Assert.True(problems.Count == 0, Report(problems));
        }

        [Theory]
        [MemberData(nameof(PreparedFoliageReceivers))]
        public void OpaqueReceivers_AppendAtmosphereAfterTheirOwnSetZeroPrefix(string id, string variant, int prefix)
        {
            var program = Render3DShaderBundle.Get(id, variant);
            Declaration[] atmosphere =
            [
                new(0, prefix, GpuResourceKind.UniformBuffer, "Atmo"),
                new(0, prefix + 1, GpuResourceKind.TextureReadOnly, "SkyView"),
                new(0, prefix + 2, GpuResourceKind.Sampler, "SkySampler"),
            ];
            if (prefix == 11)
                atmosphere = [.. atmosphere, new(0, 14, GpuResourceKind.TextureReadOnly, "InteriorCut")];
            int waterBinding = prefix == 11 ? 15 : prefix + 3;
            atmosphere = [.. atmosphere,
                new(0, waterBinding, GpuResourceKind.StructuredBufferReadOnly, "WaterVolumes"),
                new(0, waterBinding + 1, GpuResourceKind.TextureReadOnly, "CausticMap"),
                new(0, waterBinding + 2, GpuResourceKind.Sampler, "CausticSampler")];
            // The rigid model layout ends with the material tail (#1776), after the water bindings.
            if (prefix == 11)
                atmosphere = [.. atmosphere,
                    new(0, 18, GpuResourceKind.Sampler, "NormalSamp"),
                    new(0, 19, GpuResourceKind.Sampler, "RoughnessSamp"),
                    new(0, 20, GpuResourceKind.TextureReadOnly, "EmissiveMap"),
                    new(0, 21, GpuResourceKind.Sampler, "EmissiveSamp"),
                    new(0, 22, GpuResourceKind.UniformBuffer, "MaterialParams")];
            Assert.Equal(atmosphere, program.Bindings.Where(d => d.Set == 0 && d.Binding >= prefix)
                .Select(d => new Declaration(d.Set, d.Binding, d.Kind, d.Name)).ToArray());
        }

        [Theory]
        [InlineData("water.bounded")]
        [InlineData("water.triangle")]
        [InlineData("water.clipmap-triangle")]
        public void WaterAndClipmap_AppendAtmosphereAfterTheDynamicWaterUniform(string name)
        {
            var elements = VulkanDescriptorLimitTests.ShippedLayouts["Water"].Elements!;
            Assert.Equal(17, elements.Length);
            Assert.Equal("Water", elements[6].Name);
            Assert.True(elements[6].Dynamic);
            Declaration[] atmosphere =
            [
                new(0, 7, GpuResourceKind.UniformBuffer, "Atmosphere"),
                new(0, 8, GpuResourceKind.TextureReadOnly, "AtmoSkyView"),
                new(0, 9, GpuResourceKind.Sampler, "AtmoSkySampler"),
                new(0, 10, GpuResourceKind.TextureReadOnly, "OpticsTex"),
                new(0, 11, GpuResourceKind.Sampler, "OpticsSamp"),
                new(0, 12, GpuResourceKind.TextureReadOnly, "ColumnShadowAtlas"),
                new(0, 13, GpuResourceKind.Sampler, "ColumnShadowSampler"),
                new(0, 14, GpuResourceKind.UniformBuffer, "WaterLitFrame"),
                new(0, 15, GpuResourceKind.TextureReadOnly, "ColumnSceneColor"),
                new(0, 16, GpuResourceKind.Sampler, "ColumnColorSampler"),
            ];
            var program = Render3DShaderBundle.Get(name);
            Assert.Equal(atmosphere, program.Bindings.Where(d => d.Set == 0 && d.Binding >= 7)
                .Select(d => new Declaration(d.Set, d.Binding, d.Kind, d.Name)).ToArray());
        }

        /// <summary>
        /// AND THE DECLARATIONS COVER THE LAYOUTS COMPLETELY, which is the half the per-declaration check above
        /// cannot see. A layout element nothing declares is a descriptor the engine writes and no stage reads,
        /// which is either a dead binding or, far worse, an array that has drifted by one and happens to still be
        /// in range at every index a shader names.
        /// </summary>
        [Theory]
        [MemberData(nameof(GraphicsPrograms))]
        public void EveryLayoutElementOfEveryShippedPipeline_IsDeclaredBySomeStageOfItsProgram(string name)
        {
            ShippedGraphicsProgram program = GraphicsByName[name];
            string[] slots = SlotsOf(name, null);
            var declarations = Parse(program.VertexGlsl).Concat(Parse(program.FragmentGlsl));
            Assert.NotEmpty(slots);
            var declared = declarations.Select(d => (d.Set, d.Binding)).ToHashSet();
            var problems = new List<string>();
            for (int set = 0; set < slots.Length; set++)
            {
                GpuResourceLayoutElement[] elements =
                    VulkanDescriptorLimitTests.ShippedLayouts[slots[set]].Elements ?? [];
                for (int binding = 0; binding < elements.Length; binding++)
                {
                    if (declared.Contains((set, binding))) continue;
                    problems.Add($"{name}: layout slot {set} ({slots[set]}) element {binding} "
                        + $"({elements[binding].Name}, {elements[binding].Kind}) is declared by no stage of "
                        + "the program. Either the pipeline's layout array carries a resource nothing reads, "
                        + "or it has drifted out of step with the shader sources.");
                }
            }
            Assert.True(problems.Count == 0, Report(problems));
        }

        static readonly (string Assembly, string Program, string Variant, string Pipeline)[] BundledProgramPipelines =
        [
            ("KhaozEngine.Render2D", "canvas", "", "Canvas"),
            ("KhaozEngine.Render2D", "canvas", "short", "Canvas"),
            ("KhaozEngine.Render2D", "canvas", "compact", "Canvas"),
            ("KhaozEngine.Render2D", "sprite", "", "SpriteBatch"),
            ("KhaozEngine.Render2D", "sprite.masked", "", "SpriteBatch masked"),
            ("KhaozEngine.Gpu", "scaledCopy", "", "GpuScaledCopy"),
            .. CoverageProgramPipelines(),
            ("KhaozEngine.Render3D", "shadow.cascade", "", "ShadowMapRenderer depth"),
            ("KhaozEngine.Render3D", "shadow.cascade-dissolve", "", "ShadowMapRenderer dissolve depth"),
            ("KhaozEngine.Render3D", "shadow.cascade-dissolve-inverted", "", "ShadowMapRenderer dissolve depth"),
            ("KhaozEngine.Render3D", "shadow.cascade-cutout", "", "ShadowMapRenderer cutout depth"),
            ("KhaozEngine.Render3D", "shadow.cascade-cutout-inverted", "", "ShadowMapRenderer cutout depth"),
            ("KhaozEngine.Render3D", "shadow.cascade-skinned", "", "ShadowMapRenderer skinned depth"),
            ("KhaozEngine.Render3D", "shadow.cascade-skinned-dissolve", "", "ShadowMapRenderer skinned depth"),
            ("KhaozEngine.Render3D", "shadow.cascade-skinned-dissolve-inverted", "", "ShadowMapRenderer skinned depth"),
            ("KhaozEngine.Render3D", "shadow.point", "", "PointShadowRenderer"),
            ("KhaozEngine.Render3D", "shadow.point-dissolve", "", "PointShadowRenderer dissolve"),
            ("KhaozEngine.Render3D", "shadow.point-dissolve-inverted", "", "PointShadowRenderer dissolve"),
            ("KhaozEngine.Render3D", "shadow.point-clear", "", "PointShadowRenderer"),
            ("KhaozEngine.Render3D", "shadow.point-skinned", "", "PointShadowRenderer skinned"),
            ("KhaozEngine.Render3D", "shadow.point-skinned-dissolve", "", "PointShadowRenderer skinned dissolve"),
            ("KhaozEngine.Render3D", "shadow.point-skinned-dissolve-inverted", "", "PointShadowRenderer skinned dissolve inverted"),
            ("KhaozEngine.Render3D", "effects.beam", "", "BeamRenderer"),
            ("KhaozEngine.Render3D", "effects.beam", "visibility3", "BeamRenderer"),
            ("KhaozEngine.Render3D", "effects.beam-motion", "", "BeamRenderer"),
            ("KhaozEngine.Render3D", "effects.beam-motion", "visibility4", "BeamRenderer"),
            ("KhaozEngine.Render3D", "effects.billboard", "", "BillboardRenderer"),
            ("KhaozEngine.Render3D", "effects.distortion", "", "DistortionRenderer"),
            ("KhaozEngine.Render3D", "effects.line", "", "DepthLineRenderer"),
            ("KhaozEngine.Render3D", "effects.overlay-mesh", "", "OverlayMeshRenderer"),
            ("KhaozEngine.Render3D", "effects.overlay-mesh", "visibility3", "OverlayMeshRenderer"),
            ("KhaozEngine.Render3D", "effects.overlay-mesh-motion", "", "OverlayMeshRenderer"),
            ("KhaozEngine.Render3D", "effects.overlay-mesh-motion", "visibility4", "OverlayMeshRenderer"),
            ("KhaozEngine.Render3D", "effects.particle", "", "ParticleRenderer"),
            ("KhaozEngine.Render3D", "effects.textured-billboard", "", "TexturedBillboardRenderer"),
            ("KhaozEngine.Render3D", "effects.textured-billboard", "visibility3", "TexturedBillboardRenderer"),
            ("KhaozEngine.Render3D", "effects.textured-billboard-motion", "", "TexturedBillboardRenderer"),
            ("KhaozEngine.Render3D", "effects.textured-billboard-motion", "visibility4", "TexturedBillboardRenderer"),
            ("KhaozEngine.Render3D", "effects.trail", "", "TrailRenderer"),
            ("KhaozEngine.Render3D", "effects.trail", "visibility3", "TrailRenderer"),
            ("KhaozEngine.Render3D", "effects.trail-motion", "", "TrailRenderer"),
            ("KhaozEngine.Render3D", "effects.trail-motion", "visibility4", "TrailRenderer"),
            ("KhaozEngine.Render3D", "outline.silhouette", "", "SilhouetteRenderer"),
            ("KhaozEngine.Render3D", "outline.silhouette", "visibility3", "SilhouetteRenderer"),
            ("KhaozEngine.Render3D", "outline.silhouette-motion", "", "SilhouetteRenderer"),
            ("KhaozEngine.Render3D", "outline.silhouette-motion", "visibility4", "SilhouetteRenderer"),
            ("KhaozEngine.Render3D", "outline.rigid-full", "", "TargetOutlineRenderer rigid full"),
            ("KhaozEngine.Render3D", "outline.rigid-visible", "", "TargetOutlineRenderer rigid visible"),
            ("KhaozEngine.Render3D", "outline.skinned-full", "", "TargetOutlineRenderer skinned full"),
            ("KhaozEngine.Render3D", "outline.skinned-visible", "", "TargetOutlineRenderer skinned visible"),
            ("KhaozEngine.Render3D", "outline.composite", "", "TargetOutlineRenderer composite"),
            ("KhaozEngine.Render3D", PostProgramIds.Blit, "", "PixelPostProcess blit"),
            ("KhaozEngine.Render3D", PostProgramIds.Edge, "", "PixelPostProcess edge"),
            ("KhaozEngine.Render3D", PostProgramIds.EdgeTemporal, "", "PixelPostProcess temporal edge"),
            ("KhaozEngine.Render3D", PostProgramIds.Tonemap, "", "PixelPostProcess tone"),
            ("KhaozEngine.Render3D", PostProgramIds.Tonemap, PostProgramIds.TonemapGradeVariant, "ColorGradeTonemap"),
            ("KhaozEngine.Render3D", PostProgramIds.Fxaa, "", "PixelPostProcess fxaa"),
            ("KhaozEngine.Render3D", PostProgramIds.BloomBright, "", "PixelPostProcess bright"),
            ("KhaozEngine.Render3D", PostProgramIds.BloomBlur, "", "PixelPostProcess blur"),
            ("KhaozEngine.Render3D", PostProgramIds.BloomComposite, "", "PixelPostProcess composite"),
            ("KhaozEngine.Render3D", PostProgramIds.DistortionApply, "", "PixelPostProcess apply"),
            ("KhaozEngine.Render3D", PostProgramIds.Palette, "", "PixelPostProcess pal"),
            ("KhaozEngine.Render3D", PostProgramIds.TransitionSolid, "", "TransitionRenderer solid"),
            ("KhaozEngine.Render3D", PostProgramIds.TransitionCrossfade, "", "TransitionRenderer cross"),
            ("KhaozEngine.Render3D", PostProgramIds.MotionVectorsView, "", "MotionVectorsView"),
            ("KhaozEngine.Render3D", "sky.transmittance", "", "AtmosphereRenderer transmittance"),
            ("KhaozEngine.Render3D", "sky.multi-scattering", "", "AtmosphereRenderer multi-scattering"),
            ("KhaozEngine.Render3D", "sky.sky-view", "", "AtmosphereRenderer sky-view"),
            ("KhaozEngine.Render3D", "sky.background", "", "SkyRenderer"),
            ("KhaozEngine.Render3D", "sky.starfield", "", "StarfieldRenderer"),
            ("KhaozEngine.Render3D", "temporal.accumulate", "checked", "TemporalSplitResolve accumulate"),
            ("KhaozEngine.Render3D", "temporal.accumulate", "certified", "TemporalSplitResolve fully lit accumulate"),
            ("KhaozEngine.Render3D", "temporal.accumulate-display", "checked", "TemporalSplitResolve accumulate at display size"),
            ("KhaozEngine.Render3D", "temporal.accumulate-display", "certified", "TemporalSplitResolve fully lit accumulate at display size"),
            ("KhaozEngine.Render3D", "temporal.debug", "checked", "TemporalResolveRenderer debug view"),
            ("KhaozEngine.Render3D", "temporal.debug", "certified", "TemporalResolveRenderer fully lit debug view"),
            ("KhaozEngine.Render3D", "temporal.depth-store", "", "TemporalResolveRenderer depth store"),
            ("KhaozEngine.Render3D", "temporal.depth-visibility-store", "", "TemporalResolveRenderer depth visibility store"),
            ("KhaozEngine.Render3D", "temporal.detail-classify", "", "TemporalDetailPass classify"),
            ("KhaozEngine.Render3D", "temporal.detail-classify-store", "", "TemporalDetailPass classify and store"),
            ("KhaozEngine.Render3D", "temporal.detail-resolve", "", "TemporalDetailPass resolve"),
            ("KhaozEngine.Render3D", "temporal.detail-update", "", "TemporalDetailPass update"),
            ("KhaozEngine.Render3D", "temporal.detail-debug", "", "TemporalResolveRenderer detail debug view"),
            ("KhaozEngine.Render3D", "temporal.detail-probe", "", "TemporalResolveRenderer detail count probe"),
            ("KhaozEngine.Render3D", "temporal.prepare", "", "TemporalSplitResolve prepare"),
            ("KhaozEngine.Render3D", "temporal.probe", "checked", "TemporalResolveRenderer count probe"),
            ("KhaozEngine.Render3D", "temporal.probe", "certified", "TemporalResolveRenderer fully lit count probe"),
            ("KhaozEngine.Render3D", "temporal.resolve", "checked", "TemporalResolveRenderer resolve"),
            ("KhaozEngine.Render3D", "temporal.resolve", "certified", "TemporalResolveRenderer fully lit resolve"),
            ("KhaozEngine.Render3D", "temporal.sharpen", "", "TemporalSharpenPass"),
            ("KhaozEngine.Render3D", "ao.horizon", "", "OpaqueAmbientOcclusion horizon"),
            ("KhaozEngine.Render3D", "ao.composite", "", "OpaqueAmbientOcclusion composite"),
            ("KhaozEngine.Render3D", "decal.ground", "", "GroundDecalRenderer"),
            ("KhaozEngine.Render3D", "decal.ground", "ambient-blob", "GroundDecalRenderer ambient blob"),
            ("KhaozEngine.Render3D", "foliage.cascade", "", "FoliageShadowRenderer depth"),
            ("KhaozEngine.Render3D", "foliage.cascade-cutout", "", "FoliageShadowRenderer cutout depth"),
            ("KhaozEngine.Render3D", "foliage.prepared-cascade", "", "FoliageShadowRenderer prepared depth"),
            ("KhaozEngine.Render3D", "foliage.prepared-cascade-cutout", "", "FoliageShadowRenderer prepared cutout depth"),
            ("KhaozEngine.Render3D", "foliage.prepared-point", "", "PointShadowRenderer prepared foliage"),
            ("KhaozEngine.Render3D", "foliage.lit", "", "ModelRenderer foliage"),
            ("KhaozEngine.Render3D", "foliage.lit", "visibility3", "ModelRenderer foliage"),
            ("KhaozEngine.Render3D", "foliage.lit", "ambient3", "ModelRenderer foliage"),
            ("KhaozEngine.Render3D", "foliage.lit", "visibility3-ambient4", "ModelRenderer foliage"),
            ("KhaozEngine.Render3D", "foliage.lit-motion", "", "ModelRenderer foliage motion"),
            ("KhaozEngine.Render3D", "foliage.lit-motion", "visibility4", "ModelRenderer foliage motion"),
            ("KhaozEngine.Render3D", "foliage.lit-motion", "ambient4", "ModelRenderer foliage motion"),
            ("KhaozEngine.Render3D", "foliage.lit-motion", "visibility4-ambient5", "ModelRenderer foliage motion"),
            ("KhaozEngine.Render3D", "foliage.opaque", "", "ModelRenderer foliage opaque"),
            ("KhaozEngine.Render3D", "foliage.opaque", "visibility3", "ModelRenderer foliage opaque"),
            ("KhaozEngine.Render3D", "foliage.opaque", "ambient3", "ModelRenderer foliage opaque"),
            ("KhaozEngine.Render3D", "foliage.opaque", "visibility3-ambient4", "ModelRenderer foliage opaque"),
            ("KhaozEngine.Render3D", "foliage.opaque-motion", "", "ModelRenderer foliage opaque motion"),
            ("KhaozEngine.Render3D", "foliage.opaque-motion", "visibility4", "ModelRenderer foliage opaque motion"),
            ("KhaozEngine.Render3D", "foliage.opaque-motion", "ambient4", "ModelRenderer foliage opaque motion"),
            ("KhaozEngine.Render3D", "foliage.opaque-motion", "visibility4-ambient5", "ModelRenderer foliage opaque motion"),
            ("KhaozEngine.Render3D", "foliage.prepared-lit", "", "ModelRenderer prepared foliage"),
            ("KhaozEngine.Render3D", "foliage.prepared-lit", "visibility3", "ModelRenderer prepared foliage"),
            ("KhaozEngine.Render3D", "foliage.prepared-lit", "ambient3", "ModelRenderer prepared foliage"),
            ("KhaozEngine.Render3D", "foliage.prepared-lit", "visibility3-ambient4", "ModelRenderer prepared foliage"),
            ("KhaozEngine.Render3D", "foliage.prepared-lit-motion", "", "ModelRenderer prepared foliage motion"),
            ("KhaozEngine.Render3D", "foliage.prepared-lit-motion", "visibility4", "ModelRenderer prepared foliage motion"),
            ("KhaozEngine.Render3D", "foliage.prepared-lit-motion", "ambient4", "ModelRenderer prepared foliage motion"),
            ("KhaozEngine.Render3D", "foliage.prepared-lit-motion", "visibility4-ambient5", "ModelRenderer prepared foliage motion"),
            ("KhaozEngine.Render3D", "foliage.prepared-opaque", "", "ModelRenderer prepared foliage opaque"),
            ("KhaozEngine.Render3D", "foliage.prepared-opaque", "visibility3", "ModelRenderer prepared foliage opaque"),
            ("KhaozEngine.Render3D", "foliage.prepared-opaque", "ambient3", "ModelRenderer prepared foliage opaque"),
            ("KhaozEngine.Render3D", "foliage.prepared-opaque", "visibility3-ambient4", "ModelRenderer prepared foliage opaque"),
            ("KhaozEngine.Render3D", "foliage.prepared-opaque-motion", "", "ModelRenderer prepared foliage opaque motion"),
            ("KhaozEngine.Render3D", "foliage.prepared-opaque-motion", "visibility4", "ModelRenderer prepared foliage opaque motion"),
            ("KhaozEngine.Render3D", "foliage.prepared-opaque-motion", "ambient4", "ModelRenderer prepared foliage opaque motion"),
            ("KhaozEngine.Render3D", "foliage.prepared-opaque-motion", "visibility4-ambient5", "ModelRenderer prepared foliage opaque motion"),
            ("KhaozEngine.Render3D", "ground.relief", "", "ModelRenderer tile ground relief"),
            ("KhaozEngine.Render3D", "ground.relief", "visibility3", "ModelRenderer tile ground relief"),
            ("KhaozEngine.Render3D", "ground.relief", "ambient3", "ModelRenderer tile ground relief"),
            ("KhaozEngine.Render3D", "ground.relief", "visibility3-ambient4", "ModelRenderer tile ground relief"),
            ("KhaozEngine.Render3D", "ground.relief-hex", "", "ModelRenderer tile ground relief hex"),
            ("KhaozEngine.Render3D", "ground.relief-hex", "visibility3", "ModelRenderer tile ground relief hex"),
            ("KhaozEngine.Render3D", "ground.relief-hex", "ambient3", "ModelRenderer tile ground relief hex"),
            ("KhaozEngine.Render3D", "ground.relief-hex", "visibility3-ambient4", "ModelRenderer tile ground relief hex"),
            ("KhaozEngine.Render3D", "ground.relief-motion", "", "ModelRenderer tile ground relief motion"),
            ("KhaozEngine.Render3D", "ground.relief-motion", "visibility4", "ModelRenderer tile ground relief motion"),
            ("KhaozEngine.Render3D", "ground.relief-motion", "ambient4", "ModelRenderer tile ground relief motion"),
            ("KhaozEngine.Render3D", "ground.relief-motion", "visibility4-ambient5", "ModelRenderer tile ground relief motion"),
            ("KhaozEngine.Render3D", "ground.relief-hex-motion", "", "ModelRenderer tile ground relief hex motion"),
            ("KhaozEngine.Render3D", "ground.relief-hex-motion", "visibility4", "ModelRenderer tile ground relief hex motion"),
            ("KhaozEngine.Render3D", "ground.relief-hex-motion", "ambient4", "ModelRenderer tile ground relief hex motion"),
            ("KhaozEngine.Render3D", "ground.relief-hex-motion", "visibility4-ambient5", "ModelRenderer tile ground relief hex motion"),
            ("KhaozEngine.Render3D", "ground.splat", "", "ModelRenderer splat"),
            ("KhaozEngine.Render3D", "ground.splat", "visibility3", "ModelRenderer splat"),
            ("KhaozEngine.Render3D", "ground.splat", "ambient3", "ModelRenderer splat"),
            ("KhaozEngine.Render3D", "ground.splat", "visibility3-ambient4", "ModelRenderer splat"),
            ("KhaozEngine.Render3D", "ground.splat-motion", "", "ModelRenderer splat motion"),
            ("KhaozEngine.Render3D", "ground.splat-motion", "visibility4", "ModelRenderer splat motion"),
            ("KhaozEngine.Render3D", "ground.splat-motion", "ambient4", "ModelRenderer splat motion"),
            ("KhaozEngine.Render3D", "ground.splat-motion", "visibility4-ambient5", "ModelRenderer splat motion"),
            ("KhaozEngine.Render3D", "ground.tile", "", "ModelRenderer tile ground"),
            ("KhaozEngine.Render3D", "ground.tile", "visibility3", "ModelRenderer tile ground"),
            ("KhaozEngine.Render3D", "ground.tile", "ambient3", "ModelRenderer tile ground"),
            ("KhaozEngine.Render3D", "ground.tile", "visibility3-ambient4", "ModelRenderer tile ground"),
            ("KhaozEngine.Render3D", "ground.tile-motion", "", "ModelRenderer tile ground motion"),
            ("KhaozEngine.Render3D", "ground.tile-motion", "visibility4", "ModelRenderer tile ground motion"),
            ("KhaozEngine.Render3D", "ground.tile-motion", "ambient4", "ModelRenderer tile ground motion"),
            ("KhaozEngine.Render3D", "ground.tile-motion", "visibility4-ambient5", "ModelRenderer tile ground motion"),
            ("KhaozEngine.Render3D", "model.cpu-skinned-dissolve-motion", "", "ModelRenderer cpu skinned motion"),
            ("KhaozEngine.Render3D", "model.cpu-skinned-dissolve-motion", "visibility4", "ModelRenderer cpu skinned motion"),
            ("KhaozEngine.Render3D", "model.cpu-skinned-dissolve-motion", "ambient4", "ModelRenderer cpu skinned motion"),
            ("KhaozEngine.Render3D", "model.cpu-skinned-dissolve-motion", "visibility4-ambient5", "ModelRenderer cpu skinned motion"),
            ("KhaozEngine.Render3D", "model.cpu-skinned-motion", "", "ModelRenderer cpu skinned motion"),
            ("KhaozEngine.Render3D", "model.cpu-skinned-motion", "visibility4", "ModelRenderer cpu skinned motion"),
            ("KhaozEngine.Render3D", "model.cpu-skinned-motion", "ambient4", "ModelRenderer cpu skinned motion"),
            ("KhaozEngine.Render3D", "model.cpu-skinned-motion", "visibility4-ambient5", "ModelRenderer cpu skinned motion"),
            ("KhaozEngine.Render3D", "model.rigid", "", "ModelRenderer"),
            ("KhaozEngine.Render3D", "model.rigid", "visibility3", "ModelRenderer"),
            ("KhaozEngine.Render3D", "model.rigid", "ambient3", "ModelRenderer"),
            ("KhaozEngine.Render3D", "model.rigid", "visibility3-ambient4", "ModelRenderer"),
            ("KhaozEngine.Render3D", "model.rigid-dissolve", "", "ModelRenderer dissolve"),
            ("KhaozEngine.Render3D", "model.rigid-dissolve", "visibility3", "ModelRenderer dissolve"),
            ("KhaozEngine.Render3D", "model.rigid-dissolve", "ambient3", "ModelRenderer dissolve"),
            ("KhaozEngine.Render3D", "model.rigid-dissolve", "visibility3-ambient4", "ModelRenderer dissolve"),
            ("KhaozEngine.Render3D", "model.rigid-motion", "", "ModelRenderer motion"),
            ("KhaozEngine.Render3D", "model.rigid-motion", "visibility4", "ModelRenderer motion"),
            ("KhaozEngine.Render3D", "model.rigid-motion", "ambient4", "ModelRenderer motion"),
            ("KhaozEngine.Render3D", "model.rigid-motion", "visibility4-ambient5", "ModelRenderer motion"),
            ("KhaozEngine.Render3D", "model.skinned", "", "ModelRenderer skinned"),
            ("KhaozEngine.Render3D", "model.skinned", "visibility3", "ModelRenderer skinned"),
            ("KhaozEngine.Render3D", "model.skinned", "ambient3", "ModelRenderer skinned"),
            ("KhaozEngine.Render3D", "model.skinned", "visibility3-ambient4", "ModelRenderer skinned"),
            ("KhaozEngine.Render3D", "model.skinned-dissolve", "", "ModelRenderer skinned dissolve"),
            ("KhaozEngine.Render3D", "model.skinned-dissolve", "visibility3", "ModelRenderer skinned dissolve"),
            ("KhaozEngine.Render3D", "model.skinned-dissolve", "ambient3", "ModelRenderer skinned dissolve"),
            ("KhaozEngine.Render3D", "model.skinned-dissolve", "visibility3-ambient4", "ModelRenderer skinned dissolve"),
            ("KhaozEngine.Render3D", "model.skinned-dissolve-motion", "", "ModelRenderer skinned motion"),
            ("KhaozEngine.Render3D", "model.skinned-dissolve-motion", "visibility4", "ModelRenderer skinned motion"),
            ("KhaozEngine.Render3D", "model.skinned-dissolve-motion", "ambient4", "ModelRenderer skinned motion"),
            ("KhaozEngine.Render3D", "model.skinned-dissolve-motion", "visibility4-ambient5", "ModelRenderer skinned motion"),
            ("KhaozEngine.Render3D", "model.skinned-motion", "", "ModelRenderer skinned motion"),
            ("KhaozEngine.Render3D", "model.skinned-motion", "visibility4", "ModelRenderer skinned motion"),
            ("KhaozEngine.Render3D", "model.skinned-motion", "ambient4", "ModelRenderer skinned motion"),
            ("KhaozEngine.Render3D", "model.skinned-motion", "visibility4-ambient5", "ModelRenderer skinned motion"),
            ("KhaozEngine.Render3D", "water.bounded", "", "WaterRenderer bounded"),
            ("KhaozEngine.Render3D", "water.caustic-field", "", "WaterCausticRenderer field"),
            ("KhaozEngine.Render3D", "water.caustic-sheet", "", "WaterCausticRenderer sheet"),
            ("KhaozEngine.Render3D", "water.caustic-subtract", "", "WaterCausticRenderer subtract"),
            ("KhaozEngine.Render3D", "water.clipmap", "", "WaterRenderer"),
            ("KhaozEngine.Render3D", "water.clipmap-triangle", "", "WaterRenderer"),
            ("KhaozEngine.Render3D", "water.surface", "", "WaterRenderer"),
            ("KhaozEngine.Render3D", "water.triangle", "", "WaterRenderer"),
        ];

        static IEnumerable<(string Assembly, string Id, string Variant, string Pipeline)> CoverageProgramPipelines()
        {
            foreach (var (id, variant, _) in BundledRender3DFragmentKeys.CoverageKeys())
            {
                string pipeline = id switch
                {
                    "coverage.model" or "coverage.model-dissolve" => "ModelRenderer coverage",
                    "coverage.model-motion" or "coverage.model-dissolve-motion" => "ModelRenderer coverage motion",
                    "coverage.cascade" or "coverage.cascade-dissolve" or "coverage.cascade-dissolve-inverted" => "Coverage cascade",
                    "coverage.point" or "coverage.point-dissolve" or "coverage.point-dissolve-inverted" => "Coverage point",
                    "coverage.outline-full" or "coverage.outline-visible" => "Coverage outline",
                    _ => throw new InvalidOperationException($"No pipeline layout for {id}."),
                };
                yield return ("KhaozEngine.Render3D", id, variant, pipeline);
            }
        }

        internal static IEnumerable<(string Id, string Variant, string Pipeline)> ShadowPrograms =>
            BundledProgramPipelines.Where(row => row.Program.StartsWith("shadow.", StringComparison.Ordinal))
                .Select(row => (row.Program, row.Variant, row.Pipeline));

        public static TheoryData<string, string, string, string> BundledPrograms
        {
            get
            {
                var cases = new TheoryData<string, string, string, string>();
                foreach (var (assembly, program, variant, pipeline) in BundledProgramPipelines)
                    cases.Add(assembly, program, variant, pipeline);
                return cases;
            }
        }

        /// <summary>A bundled program's binding table matches the layouts its pipeline is built with one to one.</summary>
        [Theory, MemberData(nameof(BundledPrograms))]
        public void EveryBundledProgram_MatchesItsPipelineLayoutsExactly(string assembly, string program, string variant, string pipeline)
        {
            GpuShaderBundle bundle = GpuShaderBundle.FromAssembly(ShippedShaderBundles.For(assembly));
            string[] slots = Assert.Single(VulkanDescriptorLimitTests.ShippedPipelines, p => p.Pipeline == pipeline).Slots;

            GpuShaderBindingCheck.RequireMatches(bundle.Get(program, variant),
                slots.Select(slot => VulkanDescriptorLimitTests.ShippedLayouts[slot]).ToArray());
        }

        public static TheoryData<string> BundleAssemblies => new(ShippedShaderBundles.Names);

        [Theory, MemberData(nameof(BundleAssemblies))]
        public void EveryBundledVariant_HasAPipeline(string assembly)
        {
            var bundle = GpuShaderBundle.FromAssembly(ShippedShaderBundles.For(assembly));
            var actual = bundle.Programs.Select(p => (p.Id, p.Variant)).OrderBy(p => p.Id, StringComparer.Ordinal)
                .ThenBy(p => p.Variant, StringComparer.Ordinal);
            var recorded = BundledProgramPipelines.Where(p => p.Assembly == assembly)
                .Select(p => (p.Program, p.Variant)).OrderBy(p => p.Program, StringComparer.Ordinal)
                .ThenBy(p => p.Variant, StringComparer.Ordinal);
            Assert.Equal(actual, recorded);
        }

        /// <summary>
        /// The independent rosters must match every discovered program name. A missing catalog item must fail
        /// even though it generates no theory case. Every mapped pipeline must also exist in the layout table.
        /// </summary>
        [Fact]
        public void EveryShippedProgram_HasAPipelineAndEveryPipelineNamedIsReal()
        {
            string[] catalog = GraphicsByName.Keys.ToArray();
            var pipelines = VulkanDescriptorLimitTests.ShippedPipelines
                .Select(p => p.Pipeline)
                .ToHashSet(StringComparer.Ordinal);

            Assert.Equal(ProgramPipelines.Keys.OrderBy(n => n, StringComparer.Ordinal),
                catalog.OrderBy(n => n, StringComparer.Ordinal));
            foreach (string pipeline in ProgramPipelines.Values)
            {
                Assert.True(pipelines.Contains(pipeline),
                    $"This map names the pipeline {pipeline}, which VulkanDescriptorLimitTests.ShippedPipelines "
                    + "does not have. A renamed pipeline has to be renamed here too.");
            }
        }

        public static TheoryData<string> GraphicsPrograms => Names(GraphicsByName.Keys);

        public static TheoryData<string, string, int> PreparedFoliageReceivers()
        {
            var cases = new TheoryData<string, string, int>();
            foreach (var (_, id, variant, _) in BundledProgramPipelines)
            {
                if (id is "foliage.prepared-lit" or "foliage.prepared-lit-motion") cases.Add(id, variant, 11);
                if (id is "foliage.prepared-opaque" or "foliage.prepared-opaque-motion") cases.Add(id, variant, 7);
            }
            return cases;
        }

        static TheoryData<string> Names(IEnumerable<string> names)
        {
            var cases = new TheoryData<string>();
            foreach (string name in names) cases.Add(name);
            return cases;
        }

        // ---- the join ------------------------------------------------------------------------------------

        internal static string[] SlotsOf(string program, List<string>? problems, string? reportAs = null)
        {
            string pipeline = ProgramPipelines.TryGetValue(program, out string? mapped) ? mapped : program;

            foreach ((string name, string[] slots) in VulkanDescriptorLimitTests.ShippedPipelines)
            {
                if (string.Equals(name, pipeline, StringComparison.Ordinal)) return slots;
            }

            problems?.Add($"{reportAs ?? program}: no shipped pipeline named {pipeline}.");
            return [];
        }

        static void Check(string program, string[] slots, in Declaration d, List<string> problems)
        {
            if (d.Set >= slots.Length)
            {
                problems.Add($"{program}: declares set = {d.Set} for {d.Name}, and its pipeline has "
                    + $"{slots.Length} layout slot(s). The set number IS the index into the pipeline's layout "
                    + "array, so this shader cannot be bound at all.");
                return;
            }

            GpuResourceLayoutElement[] elements =
                VulkanDescriptorLimitTests.ShippedLayouts[slots[d.Set]].Elements ?? [];

            if (d.Binding >= elements.Length)
            {
                problems.Add($"{program}: declares binding = {d.Binding} for {d.Name} in set {d.Set} "
                    + $"({slots[d.Set]}), which has {elements.Length} element(s). The binding number IS the index "
                    + "into the layout's element array.");
                return;
            }

            if (elements[d.Binding].Kind != d.Kind)
            {
                problems.Add($"{program}: declares {d.Name} at set {d.Set} binding {d.Binding} as {d.Kind}, and "
                    + $"{slots[d.Set]}'s element {d.Binding} ({elements[d.Binding].Name}) is "
                    + $"{elements[d.Binding].Kind}. Everything compiles and every pixel is wrong when these "
                    + "disagree, because the descriptor is written as one kind and read as another.");
            }
        }

        static string Report(List<string> problems)
            => "The shipped GLSL's set and binding numbers do not match the pipeline layout arrays they index "
                + "(decision V-S8). Vulkan inherits this numbering rather than inventing one, so a mismatch is a "
                + "reordered layout array rather than a backend bug:\n  " + string.Join("\n  ", problems);

        // ---- parsing the shipped GLSL --------------------------------------------------------------------

        readonly record struct Declaration(int Set, int Binding, GpuResourceKind Kind, string Name);

        // Memory and precision qualifiers, which GLSL allows on EITHER side of the storage keyword. Declared
        // first because the pattern below is built from this list rather than repeating it, and a static field
        // initialiser reads the ones above it.
        static readonly string[] MemoryQualifiers =
            ["readonly", "writeonly", "coherent", "volatile", "restrict", "highp", "mediump", "lowp"];

        // One layout qualifier list, then any memory qualifiers, then the storage keyword, then whatever it
        // declares up to the ; or {. The qualifier list is matched as a whole because it carries other keys in
        // shipped code (std430 first on every storage buffer, an rgba16f format qualifier on the ocean's storage
        // image), so a pattern anchored on "layout(set" alone would miss exactly the compute declarations this
        // most needs to see.
        //
        // THE MEMORY QUALIFIER GROUP IS THERE BECAUSE GLSL TAKES THEM ON EITHER SIDE of the storage keyword and
        // the canonical placement is BEFORE it: `layout(...) readonly buffer B { ... }`. A pattern that demanded
        // uniform|buffer immediately after the layout group skipped that spelling entirely. The skip is not
        // silent (the coverage test then reports the layout element as declared by no stage) but it is the wrong
        // problem reported loudly, which costs whoever reads it the time to find out the parser never saw the
        // line. Nothing shipped is spelled that way today, which is exactly why this has to be right now rather
        // than on the day a kernel is.
        static readonly Regex DeclarationPattern = new(
            @"layout\s*\((?<keys>[^)]*)\)\s*(?<memory>(?:(?:" + string.Join("|", MemoryQualifiers)
            + @")\s+)*)(?<storage>uniform|buffer)\s+(?<rest>[^;{]+)[;{]",
            RegexOptions.Compiled);

        static readonly Regex KeyPattern = new(@"\b(set|binding)\s*=\s*(\d+)", RegexOptions.Compiled);

        static IEnumerable<Declaration> Parse(string glsl)
        {
            foreach (Match match in DeclarationPattern.Matches(glsl))
            {
                int set = -1, binding = -1;
                foreach (Match key in KeyPattern.Matches(match.Groups["keys"].Value))
                {
                    int value = int.Parse(key.Groups[2].Value, CultureInfo.InvariantCulture);
                    if (key.Groups[1].Value == "set") set = value;
                    else binding = value;
                }

                // A layout qualifier with no set and no binding is a vertex input location or a workgroup size,
                // which this test has nothing to say about.
                if (set < 0 || binding < 0) continue;

                string[] declared = match.Groups["rest"].Value
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

                string[] words = declared
                    .Where(w => !MemoryQualifiers.Contains(w, StringComparer.Ordinal))
                    .ToArray();

                // Read from BOTH sides of the storage keyword, since either is legal and neither is preferred by
                // anything but habit.
                bool readOnly = match.Groups["memory"].Value
                        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                        .Concat(declared)
                        .Contains("readonly", StringComparer.Ordinal);

                yield return new Declaration(set, binding, KindOf(match.Groups["storage"].Value, words, readOnly),
                    words.Length > 0 ? words[^1] : "?");
            }
        }

        static GpuResourceKind KindOf(string storage, string[] words, bool readOnly)
        {
            string type = words.Length > 0 ? words[0] : "";

            // A storage buffer block, and the ONE place the readonly qualifier changes the answer. The engine
            // declares no buffer readonly today, and the qualifier is read rather than assumed away because a
            // readonly block is the other engine kind and both are legal. It deliberately does NOT do the same
            // for a storage image: a readonly image2D is still a storage image to Vulkan, the same descriptor
            // type as a writable one, so mapping it to the sampled-texture kind would be a new bug rather than a
            // fixed one.
            if (string.Equals(storage, "buffer", StringComparison.Ordinal))
            {
                return readOnly
                    ? GpuResourceKind.StructuredBufferReadOnly
                    : GpuResourceKind.StructuredBufferReadWrite;
            }

            if (type.StartsWith("image", StringComparison.Ordinal)) return GpuResourceKind.TextureReadWrite;
            if (type.StartsWith("texture", StringComparison.Ordinal)) return GpuResourceKind.TextureReadOnly;
            if (string.Equals(type, "sampler", StringComparison.Ordinal)) return GpuResourceKind.Sampler;

            // Anything else after `uniform` is a block name, and a block is a uniform buffer. The shared GLSL
            // declares texture2D and sampler SEPARATELY and never a combined sampler2D, which is the convention
            // the descriptor mapping already relies on (8.1), so there is no combined case to model.
            return GpuResourceKind.UniformBuffer;
        }
    }
}
