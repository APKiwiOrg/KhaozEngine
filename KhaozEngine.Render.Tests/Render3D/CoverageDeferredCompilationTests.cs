using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class CoverageDeferredCompilationTests
{
    [Theory]
    [InlineData("compute")]
    [InlineData("model")]
    [InlineData("cascade")]
    [InlineData("outline")]
    [InlineData("point")]
    [InlineData("variant")]
    [InlineData("variant-legacy")]
    [InlineData("variant-late")]
    public void Deferred_compilation_refuses_inside_the_optional_transaction_before_binding(string owner)
    {
        bool Refuse(GpuShaderProgram program) => owner switch
        {
            "model" => program.Id == "coverage.model",
            "cascade" => program.Id == "coverage.cascade",
            "outline" => program.Id == "coverage.outline-full",
            "point" => program.Id == "coverage.point",
            "variant" or "variant-legacy" or "variant-late" => program.Id == "coverage.model-motion",
            _ => throw new InvalidOperationException(),
        };
        bool variant = owner.StartsWith("variant", StringComparison.Ordinal);
        using var fixture = new CoveragePublicationFixture(deferred: true,
            deferredFailure: owner == "compute" ? static program => program.Id == "coverage.carry-basis" : null);
        fixture.Scene.Post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
        fixture.Begin(); fixture.Scene.AddLight(Vector3.UnitY, Color.White, 10, 1, LightShadow.Dynamic);
        fixture.Record(); fixture.Submit();
        if (variant)
        {
            fixture.Begin(); fixture.Queue(outlines: true); fixture.Record(); fixture.Submit();
            Assert.NotEmpty(fixture.Evidence);
            fixture.Scene.ForceTemporalForTests = owner != "variant-late";
        }
        var history = fixture.History;
        if (owner != "compute") fixture.Device.FailDeferredGraphicsCompilation = Refuse;
        fixture.Begin(); fixture.Queue(outlines: true);
        fixture.Scene.AddLight(Vector3.UnitY, Color.White, 10, 1, LightShadow.Dynamic);
        if (owner == "variant-late") fixture.Record(false, () => fixture.Scene.ForceTemporalForTests = true);
        else fixture.Record(owner == "variant-legacy");
        Assert.Empty(fixture.Evidence);
        Assert.Equal(CoverageFailureCode.UnsupportedAdapter, fixture.Scene.CoverageFailureFor(fixture.Host.Actor).Code);
        Assert.Equal(history, fixture.History);
        var refused = fixture.Device.DeferredPrograms.Where(program => program.Fails).ToArray();
        Assert.NotEmpty(refused);
        Assert.All(refused, program => Assert.False(program.NativeConsumed));
        Assert.Contains(fixture.Commands.PipelineBinds.OfType<FakePipeline>(), pipeline => pipeline.Request is { } r
            && r.Program?.Id is "model.skinned" or "model.skinned-motion");
        fixture.Submit();
        Assert.Equal(history, fixture.History);
        fixture.Device.FailDeferredCompilation = null;
        fixture.Device.FailDeferredGraphicsCompilation = null;
        fixture.Begin(); fixture.Queue(); fixture.Record(); fixture.Submit();
        Assert.Empty(fixture.Evidence);
        Assert.Equal(CoverageFailureCode.UnsupportedAdapter, fixture.Scene.CoverageFailureFor(fixture.Host.Actor).Code);
        fixture.Scene.Dispose();
        Assert.NotEmpty(fixture.Device.DeferredPrograms);
        Assert.All(fixture.Device.DeferredPrograms, program => Assert.True(program.Disposed));
        Assert.NotEmpty(fixture.Device.Resources.Pipelines);
        Assert.All(fixture.Device.Resources.Pipelines, pipeline => Assert.True(pipeline.Disposed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstUseAoVariantRefusalKeepsOrdinaryCoveredDraws(bool refuseDisposal)
    {
        using var fixture = new CoveragePublicationFixture(deferred: true);
        fixture.Device.FailDeferredGraphicsCompilation = program => program.Id == "coverage.model"
            && program.Variant.Contains("ambient", StringComparison.Ordinal);
        if (refuseDisposal)
            fixture.Device.BeforeDeferredGraphicsJoin = () =>
            {
                var failed = Assert.Single(fixture.Device.DeferredPrograms.OfType<CoverageDeferredShaderSet>(), shader => shader.Fails);
                failed.RefuseNextDisposal = true;
                fixture.Device.BeforeDeferredGraphicsJoin = null;
            };
        fixture.Scene.Post.AmbientOcclusion.Enabled = true;
        fixture.Begin(); fixture.Queue(); fixture.Record(); fixture.Submit();

        Assert.NotEmpty(fixture.Evidence);
        Assert.Equal(AmbientOcclusionStatus.ResourceUnavailable, fixture.Scene.EffectiveAmbientOcclusion);
        var failedShader = Assert.Single(fixture.Device.DeferredPrograms.OfType<CoverageDeferredShaderSet>(), shader => shader.Fails);
        Assert.Same(failedShader.Failure, Assert.IsType<ShaderValidationException>(fixture.Scene.AmbientOcclusionFailure));
        Assert.Equal(0, fixture.Scene.AmbientOcclusionTextureBytes);

        fixture.Begin(); fixture.Queue(); fixture.Record(); fixture.Submit();
        Assert.NotEmpty(fixture.Evidence);
        Assert.Equal(AmbientOcclusionStatus.ResourceUnavailable, fixture.Scene.EffectiveAmbientOcclusion);
        fixture.Scene.Dispose();
        Assert.True(failedShader.Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StrictAoRefusalLeavesCoverageUsableAndRetryJoinsOnlyWorkingShaders(bool refuseDisposal)
    {
        using var fixture = new CoveragePublicationFixture(deferred: true, maxColorAttachments: 8);
        fixture.Begin(); fixture.Queue(); fixture.Record(); fixture.Submit();
        Assert.Contains(fixture.Evidence, entry => entry.Pass == "main");
        var renderer = fixture.Scene.ModelForTests;
        var outputs = new GpuOutputDescription(GpuPixelFormat.D32FloatS8UInt,
            [.. ModelTargets.Temporal.Colour, GpuPixelFormat.R16G16B16A16Float]);
        var device = fixture.Device;
        device.FailDeferredGraphicsCompilation = program => program.Id == "coverage.model-motion"
            && (program.Variant == "ambient4" || !refuseDisposal && program.Variant == "");
        CoverageDeferredShaderSet? failedCleanup = null;
        if (refuseDisposal)
        {
            device.BeforeDeferredGraphicsJoin = () =>
            {
                failedCleanup = Assert.Single(device.DeferredPrograms.OfType<CoverageDeferredShaderSet>(), shader => shader.Fails);
                failedCleanup.RefuseNextDisposal = true;
                device.BeforeDeferredGraphicsJoin = null;
            };
        }

        Assert.Throws<ShaderValidationException>(() => renderer.ReplaceAmbientOutput(outputs, enabled: true));
        if (refuseDisposal)
        {
            Assert.NotNull(failedCleanup);
            Assert.False(failedCleanup.RefuseNextDisposal);
            Assert.False(failedCleanup.Disposed);
        }
        Assert.False(renderer.AmbientOutputActive);
        Assert.Null(renderer.Motion);
        fixture.Begin(); fixture.Queue(); fixture.Record(); fixture.Submit();
        Assert.Contains(fixture.Evidence, entry => entry.Pass == "main");

        device.FailDeferredGraphicsCompilation = null;
        renderer.ReplaceAmbientOutput(outputs, enabled: true);
        renderer.CompleteCoverageOutputRebuild();
        Assert.False(renderer.CoverageRefused);
        Assert.True(renderer.AmbientOutputActive);
        fixture.Scene.ForceTemporalForTests = true;
        fixture.Scene.Post.AmbientOcclusion.Enabled = true;
        fixture.Begin(); fixture.Queue(); fixture.Record(); fixture.Submit();
        Assert.Equal(AmbientOcclusionStatus.Active, fixture.Scene.EffectiveAmbientOcclusion);
        Assert.Contains(fixture.Evidence, entry => entry.Pass == "motion");
        if (failedCleanup is not null) Assert.True(failedCleanup.Disposed);
    }

    static int Pipelines(CoveragePublicationFixture fixture, string programOrVertex)
        => fixture.Device.Resources.Pipelines.Count(pipeline => pipeline.Request is { } request &&
            (request.Program?.Id ?? request.VertexGlsl) == programOrVertex);

    static int LinePipelines(CoveragePublicationFixture fixture)
        => fixture.Device.Resources.Pipelines.Count(pipeline => pipeline.Request?.ProgramId == "effects.line");

    // The join waits for the whole family, so joining mid-rebuild would hold back every renderer still to queue.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Output_rebuild_queues_every_renderer_before_joining_coverage_variants(bool late)
    {
        using var fixture = new CoveragePublicationFixture(deferred: true);
        fixture.Begin(); fixture.Queue(outlines: true); fixture.Record(); fixture.Submit();
        Assert.NotEmpty(fixture.Evidence);
        int skinned = Pipelines(fixture, "model.skinned-motion"), lines = LinePipelines(fixture);
        (int Skinned, int Lines)? atJoin = null;
        fixture.Device.BeforeDeferredGraphicsJoin = () =>
            atJoin ??= (Pipelines(fixture, "model.skinned-motion"), LinePipelines(fixture));
        if (!late) fixture.Scene.ForceTemporalForTests = true;
        fixture.Begin(); fixture.Queue(outlines: true);
        fixture.Record(false, late ? () => fixture.Scene.ForceTemporalForTests = true : null);
        Assert.NotNull(atJoin);
        Assert.True(atJoin.Value.Skinned > skinned);
        Assert.True(atJoin.Value.Lines > lines);
    }

    // A rebuild waiting for its join must not read as an unready owner that later rebuilds may skip.
    [Fact]
    public void Second_output_rebuild_before_the_join_still_rebuilds_coverage_variants()
    {
        using var fixture = new CoveragePublicationFixture(deferred: true);
        fixture.Begin(); fixture.Queue(outlines: true); fixture.Record(); fixture.Submit();
        Assert.NotEmpty(fixture.Evidence);
        fixture.Scene.ForceTemporalForTests = true;
        fixture.Begin();
        fixture.Record(false, () => fixture.Scene.ForceTemporalForTests = false);
        fixture.Submit();
        fixture.Begin(); fixture.Queue(outlines: true); fixture.Record(); fixture.Submit();
        Assert.Contains(fixture.Evidence, entry => entry.Pass == "main");
        Assert.Contains(fixture.Commands.PipelineBinds.OfType<CoverageDeferredGraphicsPipeline>(),
            p => p.Inner is FakePipeline { Request.Program.Id: "coverage.model" });
    }
}
