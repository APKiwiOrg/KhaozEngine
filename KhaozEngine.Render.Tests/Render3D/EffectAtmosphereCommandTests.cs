using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class EffectAtmosphereCommandTests
{
    [Theory]
    [InlineData(false, false, "", "")]
    [InlineData(false, true, "", "visibility3")]
    [InlineData(true, false, "-motion", "")]
    [InlineData(true, true, "-motion", "visibility4")]
    public void TransparentEffectsSelectTheProgramForTheirActualOutputs(
        bool motion, bool visibility, string programSuffix, string variant)
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        var outputs = TemporalVisibilityLayoutTests.Layout(motion, visibility);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        using var beam = new BeamRenderer(device, outputs, retired);
        using var billboard = new TexturedBillboardRenderer(device, outputs, retired);
        using var trail = new TrailRenderer(device, outputs, retired);
        using var mesh = new OverlayMeshRenderer(device, outputs, retired);

        Assert.All(new[] { "beam", "textured-billboard", "trail", "overlay-mesh" }, effect =>
        {
            string id = $"effects.{effect}{programSuffix}";
            var pipelines = factory.GraphicsPipelines.Where(p =>
                p.Program is { } program && program.Id == id && program.Variant == variant).ToArray();
            Assert.NotEmpty(pipelines);
            var emitted = Assert.IsType<GpuShaderProgram>(pipelines[0].Program).Fragment.Hlsl;
            string[] targets = Regex.Matches(emitted, @"(float4?) \w+ : SV_Target(\d+);")
                .Select(m => $"{m.Groups[1].Value}:{m.Groups[2].Value}").ToArray();
            string[] expected = ["float4:0", "float4:1", "float4:2"];
            if (motion) expected = [.. expected, "float4:3"];
            if (visibility) expected = [.. expected, motion ? "float:4" : "float:3"];
            Assert.Equal(expected, targets);

            Assert.All(pipelines, pipeline =>
            {
                Assert.Equal(outputs.Colour, pipeline.Description.Outputs.Colour);
                Assert.Equal(outputs.Colour.Length, pipeline.Description.BlendAttachments.Length);
                Assert.All(pipeline.Description.BlendAttachments.Skip(1),
                    blend => Assert.Equal(GpuBlendAttachment.PreserveDestination, blend));
            });
        });
    }

    [Theory]
    [InlineData("effects.billboard", 1)]
    [InlineData("effects.beam", 1)]
    [InlineData("effects.beam-motion", 1)]
    [InlineData("effects.trail", 1)]
    [InlineData("effects.trail-motion", 1)]
    [InlineData("effects.textured-billboard", 3)]
    [InlineData("effects.textured-billboard-motion", 3)]
    [InlineData("effects.particle", 6)]
    public void EffectProgramsBindTheSharedFogTailAtTheActualPrefix(string id, int prefix)
    {
        var program = Render3DShaderBundle.Get(id);
        Assert.Equal(prefix + 3, program.Bindings.Count);
        Assert.Equal(
            new[]
            {
                (0, prefix, "Atmosphere", GpuResourceKind.UniformBuffer),
                (0, prefix + 1, "AtmoSkyView", GpuResourceKind.TextureReadOnly),
                (0, prefix + 2, "AtmoSkySampler", GpuResourceKind.Sampler),
            },
            program.Bindings.Skip(prefix).Select(b => (b.Set, b.Binding, b.Name, b.Kind)));
    }

    [Theory]
    [InlineData("effects.billboard", 1)]
    [InlineData("effects.particle", 6)]
    public void EffectDrawBindsTheSceneAtmosphereAtItsHostPrefix(string id, int prefix)
    {
        using var rig = new HeadlessSceneRig();
        rig.Scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
        rig.Scene.Camera.Frame(Vector3.Zero, new Vector3(6, 4, 6));
        using var commands = new RecordingGpuCommandList(new NullGpuCommandList())
        {
            CaptureBindings = true,
            CaptureInstancedBindings = true,
        };
        rig.Frame(scene =>
        {
            if (id == "effects.billboard")
                scene.DrawBillboard(Vector3.Zero, 1f, Color.White);
            else
                scene.DrawParticle(new ParticleSprite { Position = Vector3.Zero, Size = 1f, Color = Color.White });
        }, commands);

        var draw = Assert.Single(commands.Bindings, b => (b.Pipeline as FakePipeline)?.Request?.ProgramId == id);
        var set = Assert.IsType<FakeResourceSet>(draw.Sets[0].Set);
        var layout = Assert.IsType<FakeResourceLayout>(set.Layout).Description.Elements;
        Assert.Equal(prefix + 3, layout.Length);
        Assert.Equal(prefix + 3, set.Resources.Length);
        Assert.Equal(new[] { "Atmosphere", "AtmoSkyView", "AtmoSkySampler" }, layout.Skip(prefix).Select(e => e.Name));
        Assert.Equal(new[] { GpuResourceKind.UniformBuffer, GpuResourceKind.TextureReadOnly, GpuResourceKind.Sampler },
            layout.Skip(prefix).Select(e => e.Kind));
        Assert.All(layout.Skip(prefix), e => Assert.Equal(GpuShaderStages.Fragment, e.Stages));
        var atmosphere = rig.Scene.AtmosphereForTests.Bindings;
        Assert.Same(atmosphere.Uniforms, set.Resources[prefix]);
        Assert.Same(atmosphere.SkyView, set.Resources[prefix + 1]);
        Assert.Same(atmosphere.SkySampler, set.Resources[prefix + 2]);
    }

    [Fact]
    public void ScreenOverlaysAndDepthLinesShareTheLineProgramWithTheirOwnPipelineState()
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        var display = new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm);
        var scene = new GpuOutputDescription(GpuPixelFormat.D32FloatS8UInt, GpuPixelFormat.R8G8B8A8UNorm);
        using var lines = new LineRenderer(device, display);
        using var fill = new FillRenderer(device, display);
        using var depth = new DepthLineRenderer(device, scene);

        var pipelines = factory.GraphicsPipelines.Select(p => p.Description).ToArray();
        Assert.All(factory.GraphicsPipelines, p => Assert.Equal("effects.line", p.ProgramId));
        Assert.Contains(pipelines, p => p.Topology == GpuPrimitiveTopology.LineList
            && !p.DepthStencil.DepthTestEnabled && !p.DepthStencil.DepthWriteEnabled);
        Assert.Contains(pipelines, p => p.Topology == GpuPrimitiveTopology.TriangleList
            && !p.DepthStencil.DepthTestEnabled && !p.DepthStencil.DepthWriteEnabled);
        Assert.Contains(pipelines, p => p.Topology == GpuPrimitiveTopology.LineList
            && p.DepthStencil is { DepthTestEnabled: true, DepthWriteEnabled: false, Comparison: GpuComparison.LessEqual });
    }

    [Fact]
    public void DepthLineReplacementKeepsTheWorkingPipelineWhenReadinessFails()
    {
        using var device = new FakeGpuDevice();
        var factory = (FakeGpuResourceFactory)device.Factory;
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        using var current = new RenderResources(device, 8, 8, hdrColor: false);
        using var replacement = new RenderResources(device, 8, 8, hdrColor: true);
        using var lines = new DepthLineRenderer(device, current.ColorDepthFB.Outputs);
        var working = Draw(current.ColorDepthFB);
        var refusal = new InvalidOperationException();
        factory.PipelineReadinessFailure = _ => refusal;

        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() => lines.SetOutputs(replacement.ColorDepthFB.Outputs, retired)));
        Assert.True(Assert.Single(factory.Pipelines, pipeline => !ReferenceEquals(pipeline, working)).Disposed);
        retired.FlushAll();
        Assert.Same(working, Draw(current.ColorDepthFB));
        Assert.False(working.Disposed);

        factory.PipelineReadinessFailure = null;
        lines.SetOutputs(replacement.ColorDepthFB.Outputs, retired);
        var active = Draw(replacement.ColorDepthFB);
        Assert.NotSame(working, active);
        Assert.True(active.DeviceReady);
        retired.FlushAll();
        Assert.True(working.Disposed);

        FakePipeline Draw(IGpuFramebuffer target)
        {
            IGpuPipeline? bound = null;
            using var commands = new NullGpuCommandList { PipelineBinding = pipeline => bound = pipeline };
            lines.Draw(commands, Matrix4x4.Identity, [default, default], target);
            return Assert.IsType<FakePipeline>(bound);
        }
    }

    [Theory]
    [InlineData("overlay", false, false, 2)]
    [InlineData("overlay", false, true, 2)]
    [InlineData("trail", false, false, 2)]
    [InlineData("trail", false, true, 2)]
    [InlineData("textured", false, false, 2)]
    [InlineData("textured", false, true, 2)]
    [InlineData("overlay", true, false, 3)]
    [InlineData("overlay", true, true, 3)]
    [InlineData("trail", true, false, 3)]
    [InlineData("trail", true, true, 3)]
    [InlineData("textured", true, false, 3)]
    [InlineData("textured", true, true, 3)]
    public void EffectUploads_MatchLegacyCostUnlessAtmosphereIsEnabled(
        string effect, bool enabled, bool additive, int expectedUploads)
    {
        using var rig = new HeadlessSceneRig();
        rig.Scene.Post.Atmosphere.Enabled = enabled;
        rig.Scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
        rig.Scene.Camera.Frame(Vector3.Zero, new Vector3(6, 4, 6));
        var texture = rig.Scene.LoadTexture(new byte[4], 1, 1, TextureMipPolicy.None);
        var trail = new[] { new TrailSample(new(-1, 1, 0), .1f, 1), new TrailSample(new(1, 1, 0), .1f, 1) };
        var blend = additive ? BillboardBlend.Additive : BillboardBlend.Alpha;
        void Draw(Scene3D scene)
        {
            switch (effect)
            {
                case "overlay": scene.DrawBillboard(new(0, 1, 0), .5f, Color.White, blend); break;
                case "textured": scene.DrawBillboard(texture, new(0, 1, 0), .5f, Color.White, blend); break;
                case "trail":
                    scene.DrawTrail(trail, TrailStyle.Default with
                    { Blend = additive ? TrailBlend.Additive : TrailBlend.Alpha }); break;
            }
        }

        rig.Frame(Draw);
        using var commands = new RecordingGpuCommandList(new NullGpuCommandList())
        {
            CapturePayloads = true,
            UniformWindowsOfSet = WindowsOf,
        };
        rig.Frame(commands: commands);
        int baselineUploads = commands.Uploads.Count;
        int baselineDraws = commands.DrawCount;
        commands.Clear();
        rig.Frame(Draw, commands);

        // At bd2ed647f every path uploads one vertex span and one matrix. Enabled fog adds one blend lane.
        Assert.Equal(expectedUploads, commands.Uploads.Count - baselineUploads);
        Assert.Equal(baselineDraws + 1, commands.DrawCount);
        uint uniformSize = effect == "textured" ? 512u : 80u;
        var uniforms = commands.Uploads.Where(upload => upload.Buffer.SizeInBytes == uniformSize).ToArray();
        Assert.Equal(enabled ? 2 : 1, uniforms.Length);
        var matrix = effect == "overlay" ? rig.Scene.CurrentFrameView.ViewProjection
            : rig.Scene.CurrentFrameView.JitteredViewProjection;
        foreach (var read in commands.Reads.Where(read => read.Buffer.SizeInBytes == uniformSize))
        {
            var upload = Assert.Single(uniforms, upload => ReferenceEquals(upload.Buffer, read.Buffer)
                && upload.Offset == read.Offset);
            Assert.Equal(matrix, MemoryMarshal.Read<Matrix4x4>(upload.Data));
            // This flag must travel with the frame matrix, rather than an older atmosphere ring segment.
            Assert.NotNull(upload.Data);
            Assert.Equal(80, upload.Data.Length);
            Assert.Equal(enabled ? 1f : 0f, MemoryMarshal.Read<Vector4>(upload.Data.AsSpan(64)).Y);
        }
        Assert.Contains(commands.Reads, read => read.Buffer.SizeInBytes == uniformSize);
    }

    static IReadOnlyList<UniformWindow> WindowsOf(IGpuResourceSet set)
        => Assert.IsType<FakeResourceSet>(set).Resources.Select(resource => resource switch
        {
            IGpuBuffer buffer => new UniformWindow(buffer, 0, buffer.SizeInBytes, false),
            GpuBufferRange range => new UniformWindow(range.Buffer, range.Offset, range.Size, true),
            _ => default,
        }).Where(window => window.Buffer is not null).ToArray();
}
