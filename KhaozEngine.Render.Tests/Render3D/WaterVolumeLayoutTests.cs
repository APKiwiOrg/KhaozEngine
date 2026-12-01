using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class WaterVolumeLayoutTests
{
    // The rigid model layout (water at binding 15) ends with the five-element material tail (#1776). Every other lit
    // layout still ends at its caustic sampler.
    static int MaterialTailAfter(int waterBinding) => waterBinding == 15 ? 5 : 0;

    static readonly GpuOutputDescription Outputs = new(GpuPixelFormat.D32FloatS8UInt, GpuPixelFormat.R8G8B8A8UNorm,
        GpuPixelFormat.R8G8B8A8UNorm, GpuPixelFormat.R32Float);

    static ModelRenderer NewRenderer(FakeGpuDevice device) => new(device, Outputs, 128, 1);

    static FakeResourceSet[] LiveLitSets(FakeGpuResourceFactory factory) => factory.ResourceSets
        .Where(set => !set.Disposed && set.Layout is FakeResourceLayout layout
            && layout.Description.Elements.Any(element => element.Name == "CausticMap")).ToArray();

    static void AssertBindsCausticMap(FakeResourceSet set, IGpuTexture map)
    {
        GpuResourceLayoutElement[] elements = Assert.IsType<FakeResourceLayout>(set.Layout).Description.Elements;
        int binding = Array.FindIndex(elements, element => element.Name == "CausticMap");
        Assert.Same(map, set.Resources[binding]);
        Assert.IsType<FakeSampler>(set.Resources[binding + 1]);
    }

    static FakeResourceSet DrawOpaqueFoliage(ModelRenderer renderer, FakeGpuResourceFactory factory)
    {
        using var cl = new RecordingGpuCommandList(new NullGpuCommandList()) { CaptureBindings = true };
        renderer.UploadFoliageUniforms(cl, new ModelRenderer.FoliageUniforms[1]);
        IGpuBuffer vertices = factory.CreateBuffer(new GpuBufferDescription(64, GpuBufferUsage.VertexBuffer));
        IGpuBuffer indices = factory.CreateBuffer(new GpuBufferDescription(64, GpuBufferUsage.IndexBuffer));
        renderer.DrawFoliageMesh(cl, vertices, indices, 3, GpuIndexFormat.UInt16, vertices, 0, 1, 0,
            materialSet: null, opaqueMaterial: true);
        return Assert.IsType<FakeResourceSet>(Assert.Single(cl.Bindings).Sets[0].Set);
    }

    [Theory]
    [InlineData("model.rigid", 15)]
    [InlineData("model.rigid-dissolve", 15)]
    [InlineData("model.skinned", 7)]
    [InlineData("model.skinned-dissolve", 7)]
    [InlineData("ground.splat", 6)]
    [InlineData("ground.tile", 6)]
    public void LitLayoutsAppendWaterWithoutMovingExistingBindings(string programName, int binding)
    {
        using var device = new FakeGpuDevice();
        using ModelRenderer renderer = NewRenderer(device);
        renderer.EnsureSkinnedMainCapacity(1);
        var factory = (FakeGpuResourceFactory)device.Factory;
        var pipeline = Assert.Single(factory.GraphicsPipelines, p => p.ProgramId == programName);
        var layout = Assert.IsType<FakeResourceLayout>(pipeline.Description.ResourceLayouts[0]);
        GpuResourceLayoutElement[] elements = layout.Description.Elements;
        Assert.Equal(binding + 3 + MaterialTailAfter(binding), elements.Length);
        Assert.Equal("WaterVolumes", elements[binding].Name);
        Assert.Equal(GpuResourceKind.StructuredBufferReadOnly, elements[binding].Kind);
        Assert.Equal(GpuShaderStages.Fragment, elements[binding].Stages);
        Assert.Equal("CausticMap", elements[binding + 1].Name);
        Assert.Equal(GpuResourceKind.TextureReadOnly, elements[binding + 1].Kind);
        Assert.Equal(GpuShaderStages.Fragment, elements[binding + 1].Stages);
        Assert.Equal("CausticSampler", elements[binding + 2].Name);
        Assert.Equal(GpuResourceKind.Sampler, elements[binding + 2].Kind);
        Assert.Equal(GpuShaderStages.Fragment, elements[binding + 2].Stages);
        var sets = factory.ResourceSets.Where(s => ReferenceEquals(s.Layout, layout)).ToArray();
        Assert.NotEmpty(sets);
        FakeBuffer water = Assert.Single(factory.Buffers, b => b.SizeInBytes == 652816);
        Assert.All(sets, set =>
        {
            Assert.Same(water, set.Resources[binding]);
            AssertBindsCausticMap(set, renderer.CausticMap);
        });
    }

    [Fact]
    public void EveryPreparedGlslVariantRetainsItsWaterReaderAfterOptimization()
    {
        ShippedGraphicsProgram[] programs = ShippedShaderPrograms.GraphicsPrograms()
            .Where(p => p.WaterVolumeBinding.HasValue).ToArray();
        string[] litPrograms =
        [
            "PreparedFoliage", "PreparedFoliageMotion", "PreparedFoliageOpaque", "PreparedFoliageOpaqueMotion"
        ];
        Assert.Equal(litPrograms.SelectMany(name => new[] { name, name + "Visibility" }).Order(StringComparer.Ordinal),
            programs.Select(program => program.Name).Order(StringComparer.Ordinal));
        foreach (ShippedGraphicsProgram program in programs)
        {
            CrossCompiledPair compiled = SpirvCrossCompile.GlslPairToHlsl(
                program.VertexGlsl, program.FragmentGlsl, program.Name);
            GpuResourceLayoutElement[] elements = compiled.Reflection.ResourceLayouts[0].Elements;
            int binding = program.WaterVolumeBinding!.Value;
            Assert.Equal(binding + 3 + MaterialTailAfter(binding), elements.Length);
            Assert.Equal(GpuResourceKind.StructuredBufferReadOnly, elements[binding].Kind);
            Assert.Equal(GpuResourceKind.TextureReadOnly, elements[binding + 1].Kind);
            Assert.Equal(GpuResourceKind.Sampler, elements[binding + 2].Kind);
            if (binding == 15) AssertWaterRegisters(compiled.FragmentSource, "t10", "t11", "s3");
            else AssertWaterRegisters(compiled.FragmentSource, "t6", "t7", "s2");
        }
    }

    public static TheoryData<string, string> BundledWaterReaders
    {
        get
        {
            var cases = new TheoryData<string, string>();
            foreach (var program in GpuShaderBundle.FromAssembly(typeof(ModelRenderer).Assembly).Programs)
            {
                if (ExpectedWaterRegisters(program.Id).HasValue)
                    cases.Add(program.Id, program.Variant);
            }
            return cases;
        }
    }

    // Written apart from ExpectedWaterRegisters, so a receiver dropped from that switch fails here.
    static readonly string[] ShippedWaterReaderIds =
    [
        "foliage.lit", "foliage.lit-motion", "foliage.opaque", "foliage.opaque-motion",
        "ground.relief", "ground.relief-hex", "ground.relief-hex-motion", "ground.relief-motion",
        "ground.splat", "ground.splat-motion", "ground.tile", "ground.tile-motion",
        "model.cpu-skinned-dissolve-motion", "model.cpu-skinned-motion", "model.rigid", "model.rigid-dissolve",
        "model.rigid-motion", "model.skinned", "model.skinned-dissolve", "model.skinned-dissolve-motion",
        "model.skinned-motion",
    ];

    [Fact]
    public void TheWaterReaderTheoryCoversExactlyTheShippedReceivers()
    {
        string[] selected = [.. BundledWaterReaders.Select(row => (string)row[0]).Distinct().Order(StringComparer.Ordinal)];
        Assert.Equal(ShippedWaterReaderIds.Order(StringComparer.Ordinal), selected);
    }

    [Theory, MemberData(nameof(BundledWaterReaders))]
    public void EveryBundledLitVariantRetainsItsWaterReaderAfterOptimization(string id, string variant)
    {
        var program = Render3DShaderBundle.Get(id, variant);
        AssertBundledWaterRegisters(id, program.Fragment.Hlsl);
    }

    static (string Water, string Map, string Sampler)? ExpectedWaterRegisters(string id) => id switch
    {
        "foliage.opaque" or "foliage.opaque-motion" or "foliage.prepared-opaque" or "foliage.prepared-opaque-motion"
            => ("t6", "t7", "s2"),
        "foliage.lit" or "foliage.lit-motion" or "foliage.prepared-lit" or "foliage.prepared-lit-motion"
            => ("t10", "t11", "s3"),
        _ when id.StartsWith("model.skinned", StringComparison.Ordinal) || id.StartsWith("ground.", StringComparison.Ordinal)
            => ("t3", "t4", "s1"),
        _ when id.StartsWith("model.", StringComparison.Ordinal) => ("t10", "t11", "s3"),
        _ => null,
    };

    static void AssertBundledWaterRegisters(string id, string fragment)
    {
        var (water, map, sampler) = ExpectedWaterRegisters(id)!.Value;
        Assert.Matches(BundledWaterDeclaration(water), fragment);
        AssertWaterRegisters(fragment, water, map, sampler);
    }

    static string BundledWaterDeclaration(string register)
        => $@"(?m)^\s*ByteAddressBuffer\s+WaterVolumes(?:_\d+)?\s*:\s*register\({register}\);";

    [Fact]
    public void AReceiverWithTheWaterRegisterOccupiedByADifferentResourceIsRejected()
    {
        const string id = "foliage.lit";
        string fragment = Render3DShaderBundle.Get(id).Fragment.Hlsl;
        AssertBundledWaterRegisters(id, fragment);

        string missing = Regex.Replace(fragment, BundledWaterDeclaration("t10"),
            "ByteAddressBuffer Unrelated : register(t10);");
        Assert.NotEqual(fragment, missing);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertBundledWaterRegisters(id, missing));
    }

    static void AssertWaterRegisters(string fragment, string water, string map, string sampler)
    {
        Assert.Contains($"register({water})", fragment, StringComparison.Ordinal);
        Assert.Matches($@"Texture2D<float4\s*> \S+ : register\({map}\);", fragment);
        Assert.Matches($@"SamplerState \S+ : register\({sampler}\);", fragment);
    }

    [Fact]
    public void Caustic_placeholder_is_one_owned_texel_of_one()
    {
        using var device = new FakeGpuDevice();
        var uploads = new Dictionary<IGpuTexture, byte[]>();
        device.OnTextureUpload = (texture, data) => uploads[texture] = data;
        ModelRenderer renderer = NewRenderer(device);
        FakeTexture placeholder = Assert.IsType<FakeTexture>(renderer.CausticMap);
        Assert.Equal((1u, 1u, GpuPixelFormat.R16G16B16A16Float),
            (placeholder.Width, placeholder.Height, placeholder.Format));
        Assert.Equal(new[] { (Half)1f, (Half)1f, (Half)1f, (Half)1f },
            MemoryMarshal.Cast<byte, Half>(uploads[placeholder]).ToArray());
        renderer.Dispose();
        Assert.True(placeholder.Disposed);
    }

    [Fact]
    public void Caustic_map_replacement_rebinds_every_lit_set()
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var retired = GpuRetireQueue.CreateFrameCounted(device, GpuRetireQueue.DefaultFrameDelay);
        using var renderer = new ModelRenderer(device, Outputs, 128, 1, retired);
        IGpuResourceSet rigid = renderer.CreateMaterialSet();
        IGpuResourceSet skinned = renderer.CreateSkinnedMaterialSet();
        renderer.EnsureSkinnedMainCapacity(1);
        FakeResourceSet foliageOpaque = DrawOpaqueFoliage(renderer, factory);

        IGpuTexture placeholder = renderer.CausticMap;
        FakeResourceSet[] before = LiveLitSets(factory);
        // Default, rigid material, splat frame, tile-ground frame, skinned main and the foliage opaque subset.
        Assert.Equal(6, before.Length);
        Assert.All(before, set => AssertBindsCausticMap(set, placeholder));

        IGpuResourceSet rigidBefore = rigid, skinnedBefore = skinned;
        IGpuTexture map = factory.CreateTexture(GpuTextureDescription.Texture2D(1024, 1024,
            GpuPixelFormat.R16G16B16A16Float, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        void Commit(Func<IGpuResourceSet, IGpuResourceSet> replace)
        {
            rigid = replace(rigid);
            skinned = replace(skinned);
        }
        int idles = device.WaitForIdleCalls;
        renderer.SetCausticMap(map, [rigid, skinned], Commit);

        // No drain, so a frame in flight may still read the replaced sets until the retire queue frees them.
        Assert.Equal(idles, device.WaitForIdleCalls);
        Assert.All(before, set => Assert.False(set.Disposed));
        Assert.Same(map, renderer.CausticMap);
        Assert.False(Assert.IsType<FakeTexture>(placeholder).Disposed);
        Assert.NotSame(rigidBefore, rigid);
        // Set 1 of the skinned pipeline declares no caustic binding, so it has nothing to rebuild.
        Assert.Same(skinnedBefore, skinned);
        Assert.False(Assert.IsType<FakeResourceSet>(skinnedBefore).Disposed);
        AssertBindsCausticMap(Assert.IsType<FakeResourceSet>(rigid), map);

        // The foliage opaque subset follows the default set's generation on its next draw.
        FakeResourceSet rebuiltFoliage = DrawOpaqueFoliage(renderer, factory);
        Assert.NotSame(foliageOpaque, rebuiltFoliage);
        AssertBindsCausticMap(rebuiltFoliage, map);

        // Sets created after the replacement, and the transactions that rebuild them, keep the live map.
        IGpuResourceSet created = renderer.CreateMaterialSet();
        AssertBindsCausticMap(Assert.IsType<FakeResourceSet>(created), map);
        renderer.EnsureSkinnedMainCapacity(9);
        void CommitWithCreated(Func<IGpuResourceSet, IGpuResourceSet> replace)
        {
            Commit(replace);
            created = replace(created);
        }
        renderer.EnsurePointLightCapacity(17, [rigid, skinned, created], CommitWithCreated);
        var settings = new ShadowSettings();
        settings.CommitAtlas();
        Assert.True(renderer.ReplaceShadowLayout(256, 2, settings, [rigid, skinned, created], CommitWithCreated, () => { }));
        AssertBindsCausticMap(DrawOpaqueFoliage(renderer, factory), map);
        for (int i = 0; i < GpuRetireQueue.DefaultFrameDelay; i++) retired.BeginFrame();
        Assert.True(Assert.IsType<FakeResourceSet>(rigidBefore).Disposed);
        FakeResourceSet[] after = LiveLitSets(factory);
        Assert.Equal(7, after.Length);
        Assert.All(after, set => AssertBindsCausticMap(set, map));

        int sets = factory.ResourceSets.Count;
        renderer.SetCausticMap(map, [rigid, skinned, created], CommitWithCreated);
        Assert.Equal(sets, factory.ResourceSets.Count);
    }

    // Default, rigid material, splat frame, tile-ground frame, then skinned main, in build order.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Failed_caustic_map_replacement_keeps_every_current_set_and_can_retry(int failingSet)
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var retired = GpuRetireQueue.CreateFrameCounted(device, GpuRetireQueue.DefaultFrameDelay);
        using var renderer = new ModelRenderer(device, Outputs, 128, 1, retired);
        IGpuResourceSet material = renderer.CreateMaterialSet();
        renderer.EnsureSkinnedMainCapacity(1);
        IGpuTexture placeholder = renderer.CausticMap;
        IGpuResourceSet originalMaterial = material;
        FakeResourceSet[] live = LiveLitSets(factory);
        IGpuTexture map = factory.CreateTexture(GpuTextureDescription.Texture2D(1024, 1024,
            GpuPixelFormat.R16G16B16A16Float, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        int created = factory.ResourceSets.Count;
        factory.ThrowOnResourceSetCreate = created + failingSet;

        Assert.Throws<InvalidOperationException>(() =>
            renderer.SetCausticMap(map, [material], replace => material = replace(material)));

        Assert.Same(placeholder, renderer.CausticMap);
        Assert.Same(originalMaterial, material);
        Assert.All(live, set =>
        {
            Assert.False(set.Disposed);
            AssertBindsCausticMap(set, placeholder);
        });
        Assert.All(factory.ResourceSets.Skip(created), set => Assert.True(set.Disposed));

        factory.ThrowOnResourceSetCreate = 0;
        renderer.SetCausticMap(map, [material], replace => material = replace(material));
        Assert.Same(map, renderer.CausticMap);
        for (int i = 0; i < GpuRetireQueue.DefaultFrameDelay; i++) retired.BeginFrame();
        Assert.Equal(5, LiveLitSets(factory).Length);
        Assert.All(LiveLitSets(factory), set => AssertBindsCausticMap(set, map));
    }

    [Fact]
    public void BufferSizeAndStrideMatchThePackedClusterImage()
    {
        using var device = new FakeGpuDevice();
        using ModelRenderer renderer = NewRenderer(device);
        FakeBuffer buffer = Assert.Single(((FakeGpuResourceFactory)device.Factory).Buffers,
            b => b.SizeInBytes == 652816);
        Assert.Equal(GpuBufferUsage.StructuredBufferReadOnly, buffer.Usage);
        Assert.Equal(16u, buffer.StructureByteStride);
        Assert.Equal((uint)(WaterVolumeClusterBuilder.ImageUIntCount * sizeof(uint)), buffer.SizeInBytes);
        Assert.Equal(3456, WaterVolumeClusterBuilder.HeaderRegionUInts);
        Assert.Equal(114048, WaterVolumeClusterBuilder.RecordRegionUInts);
        Assert.Equal(12, WaterVolumeClusterBuilder.RecordStrideUInts);
        Assert.Equal(163200, WaterVolumeClusterBuilder.WindowUIntOffset);
        Assert.Equal(40800, WaterVolumeClusterBuilder.WindowVectorIndex);
        Assert.Equal(163204, WaterVolumeClusterBuilder.ImageUIntCount);
    }

    [Fact]
    public void WaterCountUsesTheExistingClusterCameraLaneWithoutGrowingTheFrameBlock()
    {
        Assert.Equal(1312u, ModelRenderer.ClusterTailOffset);
        Assert.Equal(32u, ModelRenderer.ClusterTailBytes);
        foreach (string source in new[] { ShaderSources.ModelFrag, ShaderSources.SkinnedModelFrag,
            ShaderSources.FoliageVert, ShaderSources.ModelMotionVert })
            Assert.Contains("vec4 ClusterCamera;", source, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void FewerStorageBuffersThanNeededRefusesTheRenderer(int reported)
    {
        using var device = new FakeGpuDevice(capabilityOverride: new GpuCapabilities(false, true)
        { MaxFragmentStorageBuffers = reported });
        LitReceiverNotSupportedException error = Assert.Throws<LitReceiverNotSupportedException>(() => NewRenderer(device));
        Assert.IsAssignableFrom<NotSupportedException>(error);
        Assert.Equal(LitReceiverRefusal.FragmentStorageBufferLimitInsufficient, error.Reason);
        Assert.Equal(3, error.RequiredCount);
        Assert.Equal(reported, error.AvailableCount);
        Assert.Equal("maxPerStageDescriptorStorageBuffers", error.CapabilityName);
        Assert.Empty(((FakeGpuResourceFactory)device.Factory).ShaderRequests);
        Assert.Empty(((FakeGpuResourceFactory)device.Factory).Buffers);
    }

    [Fact]
    public void ExactlyThreeFragmentStorageBuffersCanCreateTheRenderer()
    {
        using var device = new FakeGpuDevice(capabilityOverride: new GpuCapabilities(false, true)
        { MaxFragmentStorageBuffers = 3 });
        using ModelRenderer renderer = NewRenderer(device);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void SceneRefusesInsufficientStorageBeforeCreatingAnyGpuResources(int reported)
    {
        using var device = new FakeGpuDevice(capabilityOverride: new GpuCapabilities(false, true)
        { MaxFragmentStorageBuffers = reported });
        LitReceiverNotSupportedException error = Assert.Throws<LitReceiverNotSupportedException>(() =>
            new Scene3D(device, new(null, GpuPixelFormat.R8G8B8A8UNorm)));
        Assert.IsAssignableFrom<NotSupportedException>(error);
        Assert.Equal(LitReceiverRefusal.FragmentStorageBufferLimitInsufficient, error.Reason);
        Assert.Equal(3, error.RequiredCount);
        Assert.Equal(reported, error.AvailableCount);
        Assert.Equal("maxPerStageDescriptorStorageBuffers", error.CapabilityName);
        var factory = (FakeGpuResourceFactory)device.Factory;
        Assert.Empty(factory.Buffers);
        Assert.Empty(factory.Textures);
        Assert.Empty(factory.Framebuffers);
        Assert.Empty(factory.ResourceSets);
        Assert.Empty(factory.ShaderRequests);
        Assert.Empty(factory.ShaderSets);
        Assert.Empty(factory.GraphicsPipelines);
        Assert.Empty(factory.Pipelines);
        Assert.Empty(factory.CommandLists);
        Assert.Equal(0, factory.SamplerCreateCount);
        Assert.Equal(0, factory.ResourceLayoutCreateCount);
    }

    [Fact]
    public void NativeBackendsReportTheirStorageLimitsAndLegacyCapabilitiesKeepTheVulkanFloor()
    {
        Assert.Equal(4, default(GpuCapabilities).MaxFragmentStorageBuffers);
        Assert.Equal(4, new GpuCapabilities(false, true).MaxFragmentStorageBuffers);
        Assert.Equal(128, KhaozEngine.Gpu.D3D11.Internal.D3D11CapabilityRead.Assemble("device", 1,
            supportsShadowMaps: true, supportsCompletionFences: true).MaxFragmentStorageBuffers);
        Assert.Equal(31, KhaozEngine.Gpu.Metal.Internal.MetalCapabilityRead.Assemble("device", 1)
            .MaxFragmentStorageBuffers);
    }
}
