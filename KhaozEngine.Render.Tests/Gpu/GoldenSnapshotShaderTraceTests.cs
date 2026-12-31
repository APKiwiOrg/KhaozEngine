using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class GoldenSnapshotShaderTraceTests(ITestOutputHelper output)
{
    static readonly string[] MandatoryGraphicsPrograms =
    [
        "post.palette", "post.edge", "post.blit", "post.fxaa", "post.bloomBright", "post.bloomBlur",
        "post.bloomComposite", "post.tonemap", "post.distortionApply", "post.transitionSolid", "post.transitionCrossfade",
        "sky.transmittance", "sky.multi-scattering", "sky.sky-view", "sky.background", "sky.starfield",
        "effects.line", "effects.billboard", "effects.textured-billboard", "effects.beam", "effects.trail",
        "decal.ground", "effects.particle", "effects.distortion", "effects.overlay-mesh",
        "model.rigid", "model.rigid-dissolve", "model.skinned", "model.skinned-dissolve",
        "shadow.cascade", "shadow.cascade-dissolve", "shadow.cascade-dissolve-inverted",
        "shadow.cascade-cutout", "shadow.cascade-cutout-inverted", "shadow.cascade-skinned",
        "shadow.cascade-skinned-dissolve", "shadow.cascade-skinned-dissolve-inverted",
        "ground.splat", "ground.tile", "outline.silhouette", "outline.rigid-full", "outline.rigid-visible",
        "outline.skinned-full", "outline.skinned-visible", "outline.composite", "water.surface",
    ];

    [GpuFact]
    public void Golden3D_TexturedMeshUsesOnlyBundledShaders()
    {
        GpuBackendSelection selection = GpuBackendSelector.Resolve();
        var trace = new CompiledSceneShaderTrace(selection);
        var expected = MandatoryGraphicsPrograms.Select(id => Render3DShaderBundle.Get(id))
            .ToDictionary(program => (program.Id, program.Variant));
        string? renderer = Environment.GetEnvironmentVariable("KE_RENDERER");
        try
        {
            // The trace sees the shaders the managed renderer asks the device for.
            Environment.SetEnvironmentVariable("KE_RENDERER", "managed");
            trace.Run(() =>
            {
                var golden = new GoldenSnapshotTests(output);
                // The native renderer owns this grid, so a bake leaves this picture out.
                if (GoldenCompare.Bakes)
                    golden.CaptureTexturedMesh();
                else
                    golden.Golden3D_TexturedMesh();
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("KE_RENDERER", renderer);
            output.WriteLine($"Resolved backend {selection.Backend} ({selection.Source})");
            int sequence = 0;
            foreach (GpuShaderRequest request in trace.Requests)
            {
                string stages = string.Join(", ", request.Stages.Select(stage =>
                    $"{stage.Stage}/{stage.EntryPoint} {stage.Payload.Source}={stage.Payload.Sha256}"));
                output.WriteLine($"{++sequence} {request.Backend} {request.Route} {request.ProgramId}/{request.Variant} "
                    + $"precise={request.Options.PreciseMath} {stages}");
            }
        }

        var requests = trace.Requests;
        Assert.NotEmpty(requests);
        Assert.All(requests, request =>
        {
            Assert.Equal(selection.Backend, request.Backend);
            Assert.Equal(GpuShaderRequestRoute.Bundled, request.Route);
            Assert.NotNull(request.ProgramId);
            Assert.NotNull(request.Variant);
            var key = (request.ProgramId, request.Variant);
            Assert.Contains(key, expected.Keys);
            GpuShaderProgram program = expected[key];
            Assert.Collection(request.Stages,
                vertex => Assert.Equal(GpuShaderRequestObservation.BundleStage(selection.Backend,
                    GpuShaderStages.Vertex, program.Vertex), vertex),
                fragment => Assert.Equal(GpuShaderRequestObservation.BundleStage(selection.Backend,
                    GpuShaderStages.Fragment, program.Fragment), fragment));
            Assert.All(request.Stages, stage => Assert.True(GpuDiagnosticIdentityEncoding.ValidHash(stage.Payload.Sha256)));
        });
        var graphicsKeys = requests.Select(request => (request.ProgramId, request.Variant)).ToHashSet();
        Assert.All(MandatoryGraphicsPrograms, id => Assert.Contains((id, ""), graphicsKeys));
    }
}
