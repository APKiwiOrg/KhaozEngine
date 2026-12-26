using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

[Collection("NativeDeviceLifecycle")]
public sealed class AtmosphereRendererTests
{
    // The rigid model set: eighteen frame, material, shadow, atmosphere, interior and water bindings, then the
    // five-element material tail (#1776), which is why the water buffer is no longer its third-last resource.
    const int RigidSetLength = 23;
    static int WaterIndex(FakeResourceSet set) => set.Resources.Length == RigidSetLength ? 15 : set.Resources.Length - 3;

    [Fact]
    public void EveryOpaqueReceiver_UsesSharedFogAndAbsoluteHeight()
    {
        foreach (var (source, prefix) in new[]
        {
            (ShaderSources.ModelFrag, 11), (ShaderSources.ModelDissolveFrag, 11),
            (ShaderSources.SkinnedModelFrag, 4), (ShaderSources.SkinnedModelDissolveFrag, 4),
            (ShaderSources.FoliageOpaqueFrag, 7),
        })
        {
            Assert.Contains($"layout(std140, set=0, binding={prefix}) uniform Atmosphere", source);
            Assert.Contains("lit = atmosphereFogKeyShadowed(lit, vWorldPos, RenderOrigin.w > 0.5, ShadowMap, ShadowSamp);", source);
            Assert.Contains("fragmentRelative.y + Atmo.Origin.y", source);
            Assert.Contains("Atmo.Camera.y + Atmo.Origin.y", source);
        }
        foreach (var (id, variant, _) in VulkanShaderBindingTableTests.ShadowPrograms)
            Assert.DoesNotContain(Render3DShaderBundle.Get(id, variant).Bindings, binding =>
                binding.Name.StartsWith("Atmo", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("model.rigid", 11, 23)]
    [InlineData("model.rigid-dissolve", 11, 23)]
    [InlineData("model.skinned", 4, 10)]
    [InlineData("model.skinned-dissolve", 4, 10)]
    [InlineData("foliage.opaque", 7, 13)]
    [InlineData("water.surface", 7, 17)]
    [InlineData("water.clipmap", 7, 17)]
    public void ConsumerReflection_PinsSharedSlots(string id, int prefix, int setLength)
    {
        var program = GpuShaderBundle.FromAssembly(ShippedShaderBundles.For("KhaozEngine.Render3D")).Get(id);
        var frame = program.Bindings.Where(b => b.Set == 0).ToArray();
        Assert.Equal(Enumerable.Range(0, setLength), frame.Select(b => b.Binding));
        Assert.Equal(new[] { GpuResourceKind.UniformBuffer, GpuResourceKind.TextureReadOnly,
            GpuResourceKind.Sampler }, frame.Skip(prefix).Take(3).Select(b => b.Kind));
        bool waterSurface = id.StartsWith("water.", StringComparison.Ordinal);
        if (!waterSurface)
        {
            int waterStart = prefix == 11 ? prefix + 4 : prefix + 3;
            Assert.Equal(new[] { GpuResourceKind.StructuredBufferReadOnly, GpuResourceKind.TextureReadOnly,
                GpuResourceKind.Sampler }, frame.Skip(waterStart).Take(3).Select(b => b.Kind));
        }
        if (prefix == 11) Assert.Equal(GpuResourceKind.TextureReadOnly, frame[14].Kind);

        var vertexSlots = new SpirvStageLayout(program.Vertex.Spirv.Span).ActiveBindings();
        var fragmentSlots = new SpirvStageLayout(program.Fragment.Spirv.Span).ActiveBindings();
        int[] active = Enumerable.Range(prefix, setLength - prefix)
            .Where(slot => !waterSurface || slot is not (11 or 16)).ToArray();
        Assert.DoesNotContain(vertexSlots, slot => slot.Set == 0 && slot.Binding >= prefix);
        Assert.Equal(active.Select(slot => (0u, (uint)slot)),
            fragmentSlots.Where(slot => slot.Set == 0 && slot.Binding >= prefix));

        var layout = ConsumerFrameLayout(id);
        Assert.Equal(layout.Elements.Select(element => element.Kind), frame.Select(binding => binding.Kind));
        Assert.All(layout.Elements.Skip(prefix), element => Assert.Equal(GpuShaderStages.Fragment, element.Stages));
        AssertMetalSuffix(program, layout.Elements, prefix, active,
            waterSurface ? ["Atmosphere", "AtmoSkyView", "AtmoSkySampler"] : ["Atmo", "SkyView", "SkySampler"]);
    }

    static GpuResourceLayoutDescription ConsumerFrameLayout(string id)
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        if (id.StartsWith("water.", StringComparison.Ordinal))
        {
            using var scene = new Scene3D(device, new(null, GpuPixelFormat.R8G8B8A8UNorm), renderer: RendererKind.Managed);
            if (id == "water.clipmap")
            {
                scene.Post.Water.GridMode = WaterGridMode.Clipmap;
                scene.Begin();
                scene.DrawWater(new WaterPlane(0, 0, 0, 5, look: new WaterLook { SwellAmplitude = .01f }));
                scene.PrepareFrame(96, 64);
            }
            return FrameLayout(factory, id);
        }

        using var model = new ModelRenderer(device, ModelTargets.Base, 64, 1);
        if (id == "foliage.opaque")
        {
            model.EnsurePreparedFoliagePipeline(opaqueMaterial: true);
            return FrameLayout(factory, "foliage.prepared-opaque");
        }
        return FrameLayout(factory, id);

        static GpuResourceLayoutDescription FrameLayout(FakeGpuResourceFactory factory, string programId)
        {
            var request = Assert.Single(factory.GraphicsPipelines,
                candidate => candidate.Program is { Variant: "" } program && program.Id == programId);
            return Assert.IsType<FakeResourceLayout>(request.Description.ResourceLayouts[0]).Description;
        }
    }

    static void AssertMetalSuffix(GpuShaderProgram program, GpuResourceLayoutElement[] layout, int prefix,
        int[] active, string[] atmosphereNames)
    {
        var table = MetalBundledProgram.Msl(program).Table;
        var vertex = MetalArguments(program.Vertex, "vertex");
        var fragment = MetalArguments(program.Fragment, "fragment");
        for (int binding = prefix; binding < layout.Length; binding++)
        {
            var space = MetalIndexSpaces.For(layout[binding].Kind);
            int rank = layout.Take(binding).Count(element => MetalIndexSpaces.For(element.Kind) == space);
            Assert.True(table.TryGetIndex(0, binding, MetalShaderStage.Fragment, out var slot));
            Assert.Equal(new MetalIndexTableEntry(space, rank), slot);

            int suffix = binding - prefix;
            string name = suffix < atmosphereNames.Length ? atmosphereNames[suffix] : layout[binding].Name;
            Assert.DoesNotContain(vertex, argument => argument.Name == name);
            if (active.Contains(binding))
                Assert.Equal(new EmittedArgument(space.Word(), rank, name),
                    Assert.Single(fragment, argument => argument.Name == name));
            else
                Assert.DoesNotContain(fragment, argument => argument.Name == name);
        }

        static EmittedArgument[] MetalArguments(GpuShaderStageCode stage, string keyword)
        {
            var entry = Regex.Match(stage.Msl,
                $@"(?m)^[ \t]*(?:\[\[\s*{keyword}\s*\]\]|{keyword})\s+\w+\s+{Regex.Escape(stage.EntryPoint)}\s*\(");
            Assert.True(entry.Success);
            return MslEntryPointArguments.Parse(stage.Msl, entry.Value)
                .Select(argument => argument with { Name = Regex.Replace(argument.Name, @"_\d+$", "") }).ToArray();
        }
    }

    [Fact]
    public void DisabledFog_ReturnsBeforeDepthOrSkyWork()
    {
        string source = ShaderSources.ModelFrag;
        int transmission = source.IndexOf("vec3 atmosphereTransmittance(", StringComparison.Ordinal);
        Assert.True(transmission >= 0);
        string body = source[transmission..];
        Assert.Contains("if (Atmo.Tint.w < 0.5 || Atmo.Planet.w == 0.0) return vec3(1.0);", body);
        Assert.True(body.IndexOf("if (Atmo.Tint.w < 0.5 || Atmo.Planet.w == 0.0) return vec3(1.0);",
            StringComparison.Ordinal) < body.IndexOf("atmosphereSegmentView(fragmentRelative, distanceWorld)", StringComparison.Ordinal));
        int fog = source.IndexOf("vec3 atmosphereFog(", StringComparison.Ordinal);
        Assert.True(fog >= 0);
        body = source[fog..];
        Assert.Contains("if (!enabled) return colour;", body);
        Assert.True(body.IndexOf("if (!enabled) return colour;", StringComparison.Ordinal)
            < body.IndexOf("atmosphereTransmittance(fragmentRelative)", StringComparison.Ordinal));
        Assert.Contains("if (all(equal(transmission, vec3(1.0)))) return colour;", body);
        Assert.True(body.IndexOf("if (additive) return colour * transmission;", StringComparison.Ordinal)
            < body.IndexOf("atmosphereFogColour(", StringComparison.Ordinal));
    }

    internal static void VerifyFogBlendLayout()
    {
        Assert.Equal(80, Marshal.SizeOf<AtmosphereBindings.FogBlendUniforms>());
        Assert.Equal(64, (int)Marshal.OffsetOf<AtmosphereBindings.FogBlendUniforms>("FogBlend"));
        Assert.Equal(80u, TexturedBillboardRenderer.FramePayloadBytes);
        Assert.True(TexturedBillboardRenderer.FrameSlotBytes >= TexturedBillboardRenderer.FramePayloadBytes);
        Assert.Equal(0u, TexturedBillboardRenderer.FrameSlotBytes % 256);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EffectBuffers_PreserveBlendSlotsAndAtmosphereOwnership(bool borrowed)
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var sceneBindings = new AtmosphereBindings(device);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        var bindings = borrowed ? sceneBindings : null;
        var output = new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm);
        using (var billboards = new BillboardRenderer(device, output, bindings))
        using (var trails = new TrailRenderer(device, ModelTargets.Base, retired, bindings))
        using (var beams = new BeamRenderer(device, ModelTargets.Base, retired, bindings))
        using (var textured = new TexturedBillboardRenderer(device, ModelTargets.Base, retired, bindings))
        {
            using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1,
                GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
            using var textureSet = textured.CreateTextureSet(texture);
            Assert.Equal(5, factory.ResourceSets.Count(set => set.Resources.Length == 4));
            Assert.Equal(6, Assert.IsType<FakeResourceSet>(textureSet).Resources.Length);
            var range = Assert.IsType<GpuBufferRange>(Assert.IsType<FakeResourceSet>(textureSet).Resources[0]);
            Assert.Equal(2 * TexturedBillboardRenderer.FrameSlotBytes, range.Buffer.SizeInBytes);
            Assert.Equal(TexturedBillboardRenderer.FrameSlotBytes, range.Size);
            var effectSets = factory.ResourceSets.ToArray();
            Assert.All(effectSets.Where(set => set.Resources.Length == 4), set =>
                Assert.Equal(80u, Assert.IsAssignableFrom<IGpuBuffer>(set.Resources[0]).SizeInBytes));
            if (borrowed) Assert.All(effectSets, set => Assert.Same(sceneBindings.Uniforms, set.Resources[^3]));
        }
        Assert.All(factory.ResourceSets, set =>
        {
            Assert.True(set.Disposed);
            Assert.Equal(!borrowed, Assert.IsType<FakeBuffer>(set.Resources[^3]).Disposed);
            Assert.Equal(!borrowed, Assert.IsType<FakeTexture>(set.Resources[^2]).Disposed);
        });
    }

    [Theory]
    [InlineData(DecalBlend.Alpha, 0f)]
    [InlineData(DecalBlend.Additive, 1f)]
    public void DecalInstances_PreserveCoverageAndCarryBlendMode(DecalBlend blend, float flag)
    {
        var decal = new GroundDecal
        {
            Blend = blend,
            FillColor = new(.2f, .3f, .4f, .5f),
            OutlineColor = new(.8f, .7f, .6f, .25f),
            VoidFallback = true
        };
        var receiver = GroundDecalRenderer.PackInstance(decal, Vector4.One);
        var fallback = GroundDecalRenderer.PackVoidInstance(decal, Vector4.One);
        Assert.Equal(flag, receiver.Misc.Z);
        Assert.Equal(flag, fallback.Misc.Z);
        Assert.Equal(.5f, receiver.Fill.W);
        Assert.Equal(.25f, receiver.Outline.W);
        Assert.Equal(receiver.Fill, fallback.Fill);
    }

    [Fact]
    public void StandaloneModel_OwnsOneAtmosphereSuffixAcrossAllFrameSets()
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        FakeBuffer uniforms;
        FakeTexture sky;
        using (var model = new ModelRenderer(device, ModelTargets.Base, 64, 1))
        {
            model.EnsureSkinnedMainCapacity(1);
            var frameSets = factory.ResourceSets.Where(set => !set.Disposed
                && set.Resources[0] is IGpuBuffer buffer && buffer.SizeInBytes == ModelRenderer.UboBytes).ToArray();
            Assert.Equal(new[] { 9, 9, 10, RigidSetLength }, frameSets.Select(set => set.Resources.Length).OrderBy(n => n));
            FakeResourceSet rigid = Assert.Single(frameSets, set => set.Resources.Length == RigidSetLength);
            uniforms = Assert.IsType<FakeBuffer>(rigid.Resources[11]);
            sky = Assert.IsType<FakeTexture>(rigid.Resources[12]);
            Assert.Equal(AtmosphereRenderer.UboBytes, uniforms.SizeInBytes);
            Assert.All(frameSets, set =>
            {
                int atmosphereStart = set.Resources.Length == RigidSetLength ? 11 : set.Resources.Length - 6;
                Assert.Same(uniforms, set.Resources[atmosphereStart]);
                Assert.Same(sky, set.Resources[atmosphereStart + 1]);
                Assert.Same(rigid.Resources[13], set.Resources[atmosphereStart + 2]);
                Assert.Same(rigid.Resources[15], set.Resources[WaterIndex(set)]);
            });
        }
        Assert.True(uniforms.Disposed);
        Assert.True(sky.Disposed);
    }

    [Fact]
    public void BorrowedModel_RebuildsKeepAtmosphereAndDisposalKeepsSceneResources()
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var atmosphere = new AtmosphereBindings(device);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, GpuRetireQueue.DefaultFrameDelay);
        using (var model = new ModelRenderer(device, ModelTargets.Base, 64, 1, retired, atmosphere))
        {
            FakeBuffer water = Assert.Single(factory.Buffers, b => b.SizeInBytes == 652816);
            IGpuResourceSet rigid = model.CreateMaterialSet();
            IGpuResourceSet skinned = model.CreateSkinnedMaterialSet();
            model.EnsureSkinnedMainCapacity(1);
            AssertSuffixes();
            model.EnsureSkinnedMainCapacity(9);
            AssertSuffixes(retainedSkinnedSet: true);
            model.EnsurePointLightCapacity(17, [rigid, skinned], replace =>
            {
                rigid = replace(rigid);
                skinned = replace(skinned);
            });
            AssertSuffixes();
            var settings = new ShadowSettings();
            settings.CommitAtlas();
            Assert.True(model.ReplaceShadowLayout(128, 2, settings, [rigid, skinned], replace =>
            {
                rigid = replace(rigid);
                skinned = replace(skinned);
            }, () => { }));
            for (int i = 0; i < GpuRetireQueue.DefaultFrameDelay; i++) retired.BeginFrame();
            AssertSuffixes();

            void AssertSuffixes(bool retainedSkinnedSet = false)
            {
                var frameSets = factory.ResourceSets.Where(set => !set.Disposed
                    && set.Resources.Contains(model.PointLightBuffer)).ToArray();
                Assert.Equal(retainedSkinnedSet
                        ? new[] { 9, 9, 10, 10, RigidSetLength, RigidSetLength }
                        : new[] { 9, 9, 10, RigidSetLength, RigidSetLength },
                    frameSets.Select(set => set.Resources.Length).OrderBy(n => n));
                Assert.All(frameSets, set =>
                {
                    int atmosphereStart = set.Resources.Length == RigidSetLength ? 11 : set.Resources.Length - 6;
                    Assert.Same(atmosphere.Uniforms, set.Resources[atmosphereStart]);
                    Assert.Same(atmosphere.SkyView, set.Resources[atmosphereStart + 1]);
                    Assert.Same(atmosphere.SkySampler, set.Resources[atmosphereStart + 2]);
                    Assert.Same(water, set.Resources[WaterIndex(set)]);
                });
                var material = Assert.IsType<FakeResourceSet>(skinned);
                Assert.Equal(13, material.Resources.Length);   // eight maps and shadow bindings, then the material tail
                Assert.DoesNotContain(atmosphere.Uniforms, material.Resources);
            }
        }
        Assert.False(Assert.IsType<FakeBuffer>(atmosphere.Uniforms).Disposed);
        Assert.False(Assert.IsType<FakeTexture>(atmosphere.SkyView).Disposed);
    }

    [Theory]
    [InlineData("sky.background")]
    [InlineData("sky.starfield")]
    public void BackgroundPipeline_ReusesItsCompiledSetWithReadOnlyFarDepthAfterOutputChange(string id)
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var resources = new RenderResources(device, 8, 8, hdrColor: false);
        using var sky = id == "sky.background" ? new SkyRenderer(device, resources.ColorDepthFB.Outputs) : null;
        using var starfield = sky is null ? new StarfieldRenderer(device, resources.ColorDepthFB.Outputs) : null;
        var original = Assert.Single(factory.Pipelines);
        resources.Resize(8, 8, mipped: false, sampleCount: 4, bloomEnabled: false, hdrColor: false);
        var multisampled = resources.ColorDepthFB.Outputs;
        if (sky is not null) sky.SetOutputs(multisampled);
        else starfield!.SetOutputs(multisampled);

        using var commands = new NullGpuCommandList();
        IGpuPipeline? bound = null;
        commands.PipelineBinding = pipeline => bound = pipeline;
        if (sky is not null)
            sky.Draw(commands, resources, Matrix4x4.Identity, Matrix4x4.Identity, Vector3.UnitY, new SkySettings());
        else starfield!.Draw(commands, resources, Color.Black);
        var rebuilt = Assert.IsType<FakePipeline>(bound);
        Assert.True(original.Disposed);
        Assert.False(rebuilt.Disposed);

        GpuShaderBinding[] expected = id == "sky.background"
            ? [new("Sky", 0, 0, GpuResourceKind.UniformBuffer, 0, 0),
               new("Atmosphere", 0, 1, GpuResourceKind.UniformBuffer, 1, 1),
               new("AtmoSkyView", 0, 2, GpuResourceKind.TextureReadOnly, 0, 0),
               new("AtmoSkySampler", 0, 3, GpuResourceKind.Sampler, 0, 0)]
            : [new("Starfield", 0, 0, GpuResourceKind.UniformBuffer, 0, 0)];
        foreach (var (pipeline, samples) in new[] { (original, 1), (rebuilt, 4) })
        {
            var request = Assert.IsType<FakeGraphicsPipelineRequest>(pipeline.Request);
            var program = Assert.IsType<GpuShaderProgram>(request.Program);
            Assert.Equal(id, program.Id);
            Assert.Empty(program.Variant);
            Assert.Equal(expected, program.Bindings);
            var desc = request.Description;
            var elements = Assert.IsType<FakeResourceLayout>(Assert.Single(desc.ResourceLayouts)).Description.Elements;
            Assert.Equal(expected.Select(binding => (binding.Name, binding.Kind)), elements.Select(element => (element.Name, element.Kind)));
            Assert.All(elements, element => Assert.Equal(GpuShaderStages.Fragment, element.Stages));
            Assert.Equal(GpuPrimitiveTopology.TriangleList, desc.Topology);
            Assert.Empty(desc.VertexLayouts);
            Assert.Equal(new GpuDepthStencilState(true, false, GpuComparison.Equal), desc.DepthStencil);
            Assert.Equal(samples, desc.Outputs.SampleCount);
        }
        Assert.Same(original.Request!.Value.Description.ShaderSet, rebuilt.Request!.Value.Description.ShaderSet);
        Assert.False(Assert.IsType<FakeShaderSet>(rebuilt.Request.Value.Description.ShaderSet).Disposed);
    }

    [Theory]
    [InlineData("sky.transmittance", "Atmosphere")]
    [InlineData("sky.multi-scattering", "Atmosphere", "AtmoTransmittance", "AtmoClampSampler")]
    [InlineData("sky.sky-view", "Atmosphere", "AtmoTransmittance", "AtmoMultiScattering", "AtmoClampSampler")]
    public void ProducerPipelines_UseBundledProgramsWithExactFragmentBindings(string id, params string[] names)
    {
        using var device = new FakeGpuDevice();
        using var renderer = new AtmosphereRenderer(device);
        var pipeline = Assert.Single(((FakeGpuResourceFactory)device.Factory).GraphicsPipelines,
            request => Assert.IsType<FakeResourceLayout>(Assert.Single(request.Description.ResourceLayouts))
                .Description.Elements.Length == names.Length);
        var program = Assert.IsType<GpuShaderProgram>(pipeline.Program);
        Assert.Equal(id, program.Id);
        Assert.Empty(program.Variant);
        var elements = Assert.IsType<FakeResourceLayout>(Assert.Single(pipeline.Description.ResourceLayouts))
            .Description.Elements;
        var expected = names.Select((name, slot) => name switch
        {
            "Atmosphere" => new GpuShaderBinding(name, 0, slot, GpuResourceKind.UniformBuffer, 0, 0),
            "AtmoClampSampler" => new GpuShaderBinding(name, 0, slot, GpuResourceKind.Sampler, 0, 0),
            _ => new GpuShaderBinding(name, 0, slot, GpuResourceKind.TextureReadOnly, slot - 1, slot - 1),
        }).ToArray();
        Assert.Equal(names, elements.Select(e => e.Name));
        Assert.Equal(expected.Select(b => b.Kind), elements.Select(e => e.Kind));
        Assert.All(elements, e => Assert.Equal(GpuShaderStages.Fragment, e.Stages));
        Assert.Equal(expected, program.Bindings);
    }

    [Theory]
    [InlineData("prefix3", 3)]
    [InlineData("prefix4", 4)]
    [InlineData("prefix7", 7)]
    [InlineData("prefix11", 11)]
    public void ConsumerShaders_ReflectTheDenseBindingSuffix(string variant, int count)
    {
        var program = GpuShaderBundle.FromAssembly(typeof(AtmosphereRendererTests).Assembly)
            .Get("landing12Water.atmosphere-dense-suffix", variant);
        var layout = AtmosphereBindings.AppendLayout(Enumerable.Range(0, count).Select(i =>
            new GpuResourceLayoutElement("Prefix" + i, GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment)).ToArray());
        GpuResourceLayoutDescription[] layouts = [new(layout)];
        Assert.Equal(Enumerable.Range(0, count + 3).Select(i => (0, i, layout[i].Kind)),
            program.Bindings.Select(binding => (binding.Set, binding.Binding, binding.Kind)));
        Assert.Empty(SpirvResourceDecorations.Read(program.Vertex.Spirv.ToArray(), program.Id));
        Assert.Equal(Enumerable.Range(0, count + 3).Select(i => (0u, (uint)i)),
            new SpirvStageLayout(program.Fragment.Spirv.Span).ActiveBindings());
        GpuShaderBindingCheck.RequireMatches(program, layouts);
        AssertMetalSuffix(program, layout, count, Enumerable.Range(count, 3).ToArray(),
            ["Atmosphere", "AtmoSkyView", "AtmoSkySampler"]);
    }

    [Fact]
    public void DisabledFrames_AfterEnableUploadOnlyOnTheDisableTransition()
    {
        using var device = new FakeGpuDevice();
        using var renderer = new AtmosphereRenderer(device);
        using var sink = device.Factory.CreateCommandList();
        var commands = new CommandTallyGpuCommandList(sink);
        var post = new PixelPostProcessSettings();
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1f, 1f, .1f, 100f);

        post.Atmosphere.Enabled = true;
        renderer.Record(commands, post, Vector3.Zero, Vector3.Zero, Matrix4x4.Identity, projection, 64, 64);
        Assert.Equal(1, commands.Tally[GpuCommandKind.UpdateBuffer]);
        Assert.Equal(3, commands.Tally[GpuCommandKind.Draw]);

        post.Atmosphere.Enabled = false;
        commands.Clear();
        renderer.Record(commands, post, Vector3.Zero, Vector3.Zero, Matrix4x4.Identity, projection, 64, 64);
        Assert.Equal(1, commands.Tally[GpuCommandKind.UpdateBuffer]);
        Assert.All(Enum.GetValues<GpuCommandKind>().Where(kind => kind != GpuCommandKind.UpdateBuffer),
            kind => Assert.Equal(0, commands.Tally[kind]));

        commands.Clear();
        renderer.Record(commands, post, Vector3.Zero, Vector3.Zero, Matrix4x4.Identity, projection, 64, 64);
        Assert.All(Enum.GetValues<GpuCommandKind>(), kind => Assert.Equal(0, commands.Tally[kind]));
    }

    [GpuFact]
    public void Constructor_CreatesAllThreeProducerPipelinesOnHeadlessMetal()
    {
        if (!KhaozEngineMetal.IsPlatformSupported) return;
        using var device = new MetalBackendProvider().CreateHeadless().Device;
        using var renderer = new AtmosphereRenderer(device);
        Assert.Equal(AtmosphereRenderer.UboBytes, renderer.Bindings.Uniforms.SizeInBytes);
        Assert.Null(renderer.TransmittanceTexture);
        Assert.Null(renderer.MultiScatteringTexture);
        Assert.Equal(0, renderer.StaticBuildCount);
        Assert.Equal(0, renderer.SkyViewDrawCount);
    }

    [Fact]
    public void TransmittanceFloat32_LastColumnIsUnoccludedAndMatchesCpu()
    {
        var settings = AtmosphereSettings.Earth();
        var model = new AtmosphereModel(settings);
        var oracle = model.Tables.Transmittance;
        for (int y = 0; y < 64; y++)
        {
            var uv = new Vector2(255.5f / 256f, (y + .5f) / 64f);
            var actual = AtmosphereShaderMath.TransmittanceTexel(settings, uv);
            Assert.True(actual.X > 0f && actual.Y > 0f && actual.Z > 0f,
                $"Transmittance last-column row {y} was treated as occluded: {actual}.");
            var error = Vector3.Abs(actual - oracle[y * 256 + 255]);
            Assert.True(MathF.Max(error.X, MathF.Max(error.Y, error.Z)) <= .01f,
                $"Transmittance last-column row {y} differs from the CPU oracle: {error}.");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(51)]
    [InlineData(56)]
    public void PlanetShadowFloat32_GrazingRaysRemainVisibleButPenetratingRaysAreBlocked(int y)
    {
        const float bottom = 6360f;
        var parameters = AtmosphereShaderMath.TransmittanceParameters(
            new Vector2(255.5f / 256f, (y + .5f) / 64f), bottom, 6460f);
        var position = new Vector3(0f, parameters.X, 0f);
        var tangent = AtmosphereShaderMath.TransmittanceDirection(parameters.X, parameters.Y, bottom);
        Assert.False(AtmosphereShaderMath.PlanetOccludes(position, tangent, bottom));
        var penetrating = Vector3.Normalize(tangent - Vector3.UnitY * .01f);
        Assert.True(AtmosphereShaderMath.PlanetOccludes(position, penetrating, bottom));
        Assert.True(AtmosphereShaderMath.PlanetOccludes(position, -Vector3.UnitY, bottom));
        Assert.False(AtmosphereShaderMath.PlanetOccludes(position, Vector3.UnitY, bottom));
    }

    [GpuFact]
    public void Golden_TransmittanceLastColumnIsNonzero()
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        var device = gpu.GpuDevice;
        using var renderer = new AtmosphereRenderer(device);
        using var staging = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(256, 64,
            GpuPixelFormat.R16G16B16A16Float, GpuTextureUsage.Staging));
        using var commands = device.Factory.CreateCommandList();
        var post = new PixelPostProcessSettings();
        post.Atmosphere.Enabled = true;
        commands.Begin();
        renderer.Record(commands, post, new Vector3(0f, 2f, 0f), Vector3.Zero, Matrix4x4.Identity,
            Matrix4x4.CreatePerspectiveFieldOfView(1f, 1f, .1f, 100f), 64, 64);
        commands.CopyTexture(renderer.TransmittanceTexture!, staging);
        commands.End();
        device.Submit(commands);
        device.WaitForIdle();

        var map = device.Map(staging, GpuMapMode.Read);
        try
        {
            var texel = new byte[8];
            for (int y = 0; y < 64; y++)
            {
                Marshal.Copy(IntPtr.Add(map.Data, checked((int)(y * map.RowPitch + 255 * 8))), texel, 0, 8);
                float r = (float)BitConverter.ToHalf(texel, 0), g = (float)BitConverter.ToHalf(texel, 2);
                float b = (float)BitConverter.ToHalf(texel, 4);
                Assert.True(float.IsFinite(r) && float.IsFinite(g) && float.IsFinite(b)
                    && (r > 0f || g > 0f || b > 0f),
                    $"Rendered transmittance last-column row {y} is invalid or occluded: ({r}, {g}, {b}).");
            }
        }
        finally
        {
            device.Unmap(staging);
        }
    }

    internal static void VerifyUboLayout()
    {
        string[] names = { "Planet", "Rayleigh", "Mie", "Ozone", "GroundHaze", "Sun", "Moon", "Tint",
                "Floors", "Camera", "Origin", "SunT", "MoonT", "Right", "Up", "Back", "Ray", "Res", "Tone", "NightTint",
                "FogScatter", "FogSource", "FogHorizon", "FogShadow" };
        Assert.Equal(384, Marshal.SizeOf<AtmosphereRenderer.AtmosphereUbo>());
        Assert.Equal(384u, AtmosphereRenderer.UboBytes);
        for (int i = 0; i < names.Length; i++)
            Assert.Equal(i * 16, (int)Marshal.OffsetOf<AtmosphereRenderer.AtmosphereUbo>(names[i]));
        foreach (string source in new[] { ShaderSources.AtmosphereBindingsAt3Glsl, ShaderSources.AtmosphereBindingsAt4Glsl,
                ShaderSources.AtmosphereBindingsAt7Glsl, ShaderSources.AtmosphereBindingsAt11Glsl })
        {
            int previous = -1;
            foreach (string name in names)
            {
                int offset = source.IndexOf("vec4 " + name + ";", StringComparison.Ordinal);
                Assert.True(offset > previous, $"Atmosphere UBO lost or reordered {name}.");
                previous = offset;
            }
        }
    }


    [Fact]
    public void ToggleAndArtChanges_DoNotRebakeStaticLuts()
    {
        var s = AtmosphereSettings.Earth();
        var policy = new AtmosphereUpdatePolicy();
        Assert.Equal((false, false), policy.Decide(s));
        s.Enabled = true;
        Assert.Equal((true, true), policy.Decide(s));
        Assert.Equal((false, true), policy.Decide(s));
        s.NightTint = Vector3.One;
        s.WorldUnitsPerKilometre = 10f;
        s.AerialDistanceScale = 3f;
        s.HazeDensityPerKm = .2f;
        s.HazeScaleHeightKm = 1f;
        s.SunIlluminance = 2f;
        Assert.Equal((false, true), policy.Decide(s));
        s.Enabled = false;
        Assert.Equal((false, false), policy.Decide(s));
        s.Enabled = true;
        Assert.Equal((false, true), policy.Decide(s));
        s.MieExtinctionPerKm *= 2;
        Assert.Equal((true, true), policy.Decide(s));
        Assert.Equal((false, true), policy.Decide(s.Clone()));
    }

    [Fact]
    public void PhysicalChangesWhileDisabled_RebuildOnNextEnable()
    {
        var s = AtmosphereSettings.Earth();
        var policy = new AtmosphereUpdatePolicy();
        s.Enabled = true;
        Assert.Equal((true, true), policy.Decide(s));
        s.Enabled = false;
        s.GroundAlbedo = .5f;
        Assert.Equal((false, false), policy.Decide(s));
        s.Enabled = true;
        Assert.Equal((true, true), policy.Decide(s));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(11)]
    public void BindingSuffix_PreservesExistingSlots(int count)
    {
        var prefix = Enumerable.Range(0, count).Select(i => new GpuResourceLayoutElement(
            "Existing" + i, GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex)).ToArray();
        var result = AtmosphereBindings.AppendLayout(prefix.ToArray());
        Assert.Equal(count + 3, result.Length);
        Assert.Equal(prefix, result.Take(count));
        Assert.Equal(GpuResourceKind.UniformBuffer, result[count].Kind);
        Assert.Equal(GpuResourceKind.TextureReadOnly, result[count + 1].Kind);
        Assert.Equal(GpuResourceKind.Sampler, result[count + 2].Kind);
        Assert.All(result.Skip(count), e => Assert.Equal(GpuShaderStages.Fragment, e.Stages));

        using var device = new FakeGpuDevice();
        using var bindings = new AtmosphereBindings(device);
        IGpuBuffer[] resources = Enumerable.Range(0, count).Select(_ =>
            device.Factory.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.UniformBuffer))).ToArray();
        try
        {
            var appended = bindings.AppendResources(resources.Cast<IGpuBindableResource>().ToArray());
            Assert.Equal(count + 3, appended.Length);
            for (int i = 0; i < count; i++) Assert.Same(resources[i], appended[i]);
            Assert.Same(bindings.Uniforms, appended[count]);
            Assert.Same(bindings.SkyView, appended[count + 1]);
            Assert.Same(bindings.SkySampler, appended[count + 2]);
            Assert.Single(((FakeGpuResourceFactory)device.Factory).Textures);
        }
        finally
        {
            foreach (var resource in resources) resource.Dispose();
        }
    }

    [Fact]
    public void PackUbo_UsesAbsoluteHeightAndUnscaledCameraRays()
    {
        var s = AtmosphereSettings.Earth();
        s.Enabled = true;
        s.AerialDistanceScale = 7f;
        var frame = new AtmosphereFrame(Vector3.UnitY, -Vector3.UnitY, .03f, new(.8f, .9f, 1f),
            SunOpacity: .6f, MoonOpacity: .4f);
        var lighting = new AtmosphereLighting(default, default, default, default, new(.1f, .2f, .3f), new(.4f, .5f, .6f));
        s.AerialOnsetDistance = 80f;
        var scattering = new AtmosphereFogScattering(new(.7f, .8f, .9f), .5f, new(.01f, .02f, .03f), .8f,
            Vector3.UnitY, new(.1f, .2f, .3f), -Vector3.UnitY, new(.4f, .5f, .6f), .03f);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1f, 2f, .1f, 100f);
        projection.M31 = .02f;
        projection.M32 = -.03f;
        var u = AtmosphereRenderer.PackUbo(s, frame, lighting, scattering, new(2f, 500f, 3f), new(100f, 1500f, 200f),
            Matrix4x4.Identity, projection, 800, 600, new HdrSettings());
        Assert.Equal(new Vector4(2f, 500f, 3f, 2f), u.Camera);
        Assert.Equal(new Vector4(100f, 1500f, 200f, 0f), u.Origin);
        // FogHorizon holds the horizon sine and cosine at the camera's 2 km absolute altitude.
        double radius = s.PlanetRadiusKm + 2.0;
        Assert.Equal(s.PlanetRadiusKm / radius, u.FogHorizon.X, 6);
        Assert.Equal(-Math.Sqrt((radius - s.PlanetRadiusKm) * (radius + s.PlanetRadiusKm)) / radius, u.FogHorizon.Y, 6);
        Assert.Equal(0f, u.FogHorizon.Z);
        Assert.Equal(0f, u.FogHorizon.W);
        Assert.Equal(new Vector4(1f, 0f, 0f, 0f), u.Right);
        Assert.Equal(new Vector4(0f, 1f, 0f, 0f), u.Up);
        Assert.Equal(new Vector4(0f, 0f, 1f, 0f), u.Back);
        Assert.Equal(new Vector4(1f / projection.M11, 1f / projection.M22,
            projection.M31 / projection.M11, projection.M32 / projection.M22), u.Ray);
        Assert.Equal(new Vector4(1f / 800f, 1f / 600f, 0f, .004675f), u.Res);
        Assert.Equal(new Vector4(.1f, .2f, .3f, .6f), u.SunT);
        Assert.Equal(new Vector4(.4f, .5f, .6f, .4f), u.MoonT);
        Assert.Equal(.03f, u.Moon.W);
        Assert.Equal(7f, u.Planet.W);
        Assert.Equal(1f, u.Tint.W);
        Assert.Equal(new Vector4(.45f, .65f, 1f, 0f), u.NightTint);
        Assert.Equal(new Vector4(.7f, .8f, .9f, .5f), u.FogScatter);
        Assert.Equal(new Vector4(.01f, .02f, .03f, 80f), u.FogSource);
        Assert.Equal(new Vector4(1f, 1f, 0f, .75f), u.Tone);
        projection = Matrix4x4.CreateOrthographic(10f, 5f, .1f, 100f);
        u = AtmosphereRenderer.PackUbo(s, frame, lighting, scattering, default, default, Matrix4x4.Identity,
            projection, 800, 600, new HdrSettings { Enabled = false });
        Assert.Equal(1f, u.Res.Z);
        Assert.Equal(0f, u.Tone.X);
        Assert.Equal(1f, u.FogHorizon.X);
        Assert.True(MathF.Abs(u.FogHorizon.Y) < 1e-6f, $"Horizon cosine at sea level: {u.FogHorizon.Y}.");
    }

    [Theory]
    [InlineData(KeyLightSource.Sun, 1f, 0f, 8)]
    [InlineData(KeyLightSource.Moon, 0f, 1f, 16)]
    [InlineData(KeyLightSource.None, 0f, 0f, 0)]
    public void PackUbo_IdentifiesTheShadowCastingFogSource(KeyLightSource source, float sun, float moon, int samples)
    {
        var settings = new AtmosphereSettings { AerialShadowSamples = samples };
        var frame = new AtmosphereFrame(Vector3.UnitY, -Vector3.UnitY, .04f, Vector3.One, source);
        var packed = AtmosphereRenderer.PackUbo(settings, frame, default, default, default, default,
            Matrix4x4.Identity, Matrix4x4.Identity, 800, 600, new HdrSettings());
        Assert.Equal(new Vector4(sun, moon, samples, 0), packed.FogShadow);
    }
}
