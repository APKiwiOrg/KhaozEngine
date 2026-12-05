using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class CoverageCarryFailureTests
{
    [Theory]
    [InlineData(ShaderValidationRefusal.D3D11FxcRejected)]
    [InlineData(ShaderValidationRefusal.MetalLibraryRejected)]
    public void Bundled_native_source_rejection_rolls_back_and_allows_retry(ShaderValidationRefusal reason)
    {
        using var fixture = new CoverageCarryGpuFixture();
        var error = new ShaderValidationException(reason, "Synthetic native compile failure.")
        {
            Label = "coverage.carry-basis",
            Stage = GpuShaderStages.Compute,
            EntryPoint = CoverageCarryKernelTests.Program(2).Compute.EntryPoint,
        };
        fixture.Device.FinishCompilation = program =>
        {
            if (program.Id == error.Label) throw error;
        };

        var failure = Assert.Throws<ShaderValidationException>(
            () => fixture.Batch.TryAcquireOutput(fixture.Actor, out _, out _));
        Assert.Same(error, failure);
        Assert.Equal(reason, failure.Reason);
        Assert.Equal("coverage.carry-basis", failure.Label);
        Assert.Equal(GpuShaderStages.Compute, failure.Stage);
        Assert.False(fixture.Batch.DeviceRefused);
        var candidate = fixture.Device.StageResources.ToArray();
        Assert.NotEmpty(candidate);
        Assert.All(candidate, resource => Assert.True(resource.Disposed));

        fixture.Device.FinishCompilation = null;
        fixture.Stage();
    }

    [Fact]
    public void Rejected_native_compute_pipeline_rolls_back_and_falls_back()
    {
        using var fixture = new CoverageCarryGpuFixture();
        fixture.Device.PipelineRejection = new(ShaderValidationRefusal.MetalComputePipelineRejected, "Synthetic native pipeline refusal.");
        Assert.False(fixture.Batch.TryAcquireOutput(fixture.Actor, out _, out var failure));
        Assert.Equal(CoverageFailureCode.UnsupportedAdapter, failure.Code);
        Assert.True(fixture.Batch.DeviceRefused);
        var candidate = fixture.Device.StageResources.ToArray();
        Assert.NotEmpty(candidate);
        Assert.All(candidate, resource => Assert.True(resource.Disposed));
    }

    [Fact]
    public void Pipeline_layout_failure_preserves_binding_diagnostics_and_allows_retry()
    {
        using var fixture = new CoverageCarryGpuFixture();
        fixture.Device.DescribeLayout = layout => layout.Elements[^1].Name == "CovCurrentBuf"
            ? new GpuResourceLayoutDescription(layout.Elements[..^1])
            : layout;

        var failure = Assert.Throws<ShaderValidationException>(
            () => fixture.Batch.TryAcquireOutput(fixture.Actor, out _, out _));
        Assert.Equal(ShaderValidationRefusal.BundleLayoutMismatch, failure.Reason);
        Assert.Equal("coverage.carry-publish", failure.Label);
        Assert.Equal(GpuShaderStages.Compute, failure.Stage);
        Assert.Equal(0, failure.Set);
        Assert.Equal(4, failure.Binding);
        Assert.False(fixture.Batch.DeviceRefused);
        var candidate = fixture.Device.StageResources.ToArray();
        Assert.NotEmpty(candidate);
        Assert.All(candidate, resource => Assert.True(resource.Disposed));

        fixture.Device.DescribeLayout = null;
        fixture.Stage();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unexpected_compile_failure_rolls_back_the_entire_candidate(bool drainFails)
    {
        using var fixture = new CoverageCarryGpuFixture();
        var error = new InvalidOperationException();
        fixture.Device.RefuseDrain = drainFails;
        fixture.Device.FinishCompilation = program =>
        {
            if (program.Id == "coverage.carry-basis") throw error;
        };

        Assert.Same(error, Assert.Throws<InvalidOperationException>(
            () => fixture.Batch.TryAcquireOutput(fixture.Actor, out _, out _)));
        Assert.False(fixture.Batch.DeviceRefused);
        var candidate = fixture.Device.StageResources.ToArray();
        Assert.NotEmpty(candidate);
        Assert.All(candidate, resource => Assert.Equal(!drainFails, resource.Disposed));
        fixture.Device.RefuseDrain = false;
        fixture.Retired.FlushAll();
        Assert.All(candidate, resource => Assert.True(resource.Disposed));

        fixture.Device.FinishCompilation = null;
        fixture.Stage();
        var replacement = fixture.Device.StageResources.Except(candidate).ToArray();
        Assert.NotEmpty(replacement);
        Assert.All(replacement, resource => Assert.False(resource.Disposed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failed_setup_upload_keeps_the_recorded_buffer_alive_until_the_scene_drains(bool grow)
    {
        using var fixture = new CoverageCarryGpuFixture();
        if (grow)
        {
            fixture.Stage();
            fixture.Batch.CommitSubmitted(null);
        }
        int prior = fixture.Batch.CommittedSlot(fixture.Actor);
        var error = new InvalidOperationException();
        FakeBuffer? pending = null;
        fixture.Device.RefuseDrain = true;
        fixture.Device.FinishUpload = buffer =>
        {
            pending = (FakeBuffer)buffer;
            throw error;
        };

        Assert.Same(error, Assert.Throws<InvalidOperationException>(() =>
        {
            if (grow) fixture.Batch.Reserve(3, 0, 0, 0);
            else fixture.Batch.TryAcquireOutput(fixture.Actor, out _, out _);
        }));
        Assert.NotNull(pending);
        Assert.False(pending.Disposed);
        Assert.Equal(prior, fixture.Batch.CommittedSlot(fixture.Actor));
        fixture.Device.RefuseDrain = false;
        fixture.Retired.FlushAll();
        Assert.True(pending.Disposed);

        fixture.Device.FinishUpload = null;
        fixture.Stage();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cancelling_generated_direction_keeps_covered_positions_from_poisoned_storage(bool tangent)
    {
        var fixture = new CoverageCarryFailureFixture();
        fixture.CancellingTransport(tangent: tangent);
        fixture.Publish();
        fixture.AssertCoveredDirections();
    }

    [Theory]
    [InlineData(0u, false)]
    [InlineData(0x7fc00000u, false)]
    [InlineData(0x7f800000u, false)]
    [InlineData(0u, true)]
    [InlineData(0x7fc00000u, true)]
    [InlineData(0x7f800000u, true)]
    public void Late_direction_failure_keeps_covered_positions_and_other_vertices_unchanged(uint word, bool tangent)
    {
        var fixture = new CoverageCarryFailureFixture();
        fixture.FailingGather(fail: true, tangent: tangent);
        fixture.Work[CoverageCarryFailureFixture.Basis + 46 + (tangent ? 22 : 27)] = word;
        fixture.Publish();
        fixture.AssertCoveredDirections();
    }

    [Fact]
    public void Invalid_position_still_publishes_the_whole_uncovered_pose_from_poisoned_storage()
    {
        var fixture = new CoverageCarryFailureFixture();
        fixture.FailingGather(fail: false);
        fixture.Work[CoverageCarryFailureFixture.After + 18] = CoverageCarryFailureFixture.Poison;
        fixture.Publish();
        fixture.AssertUncovered();
    }

    [Fact]
    public void Successful_gather_publishes_complete_moved_records_from_poisoned_storage()
    {
        var fixture = new CoverageCarryFailureFixture();
        fixture.FailingGather(fail: false);
        fixture.Publish();
        Assert.Equal(0u, fixture.Errors[6]);
        Assert.DoesNotContain(CoverageCarryFailureFixture.Poison, fixture.Current);
        uint[] expected = new float[]
        {
            0, 0, -.25f, 1, 0, 0, .25f, .5f, .75f, 1, 0, 0, 0, 0, 0, 0,
            2, 0, -.25f, 1, 0, 0, .75f, .5f, .25f, 1, 1, 0, 0, 0, 0, 0,
        }.Select(BitConverter.SingleToUInt32Bits).ToArray();
        Assert.Equal(expected, fixture.Current);
    }

    // Regression: Skin's native direction rewrite stopped flushing retained tangent handedness, unlike the CPU reference.
    [Theory]
    [InlineData(true, 0x00800000u, 0x00000000u)]
    [InlineData(true, 0x80800000u, 0x80000000u)]
    [InlineData(true, 0x80000001u, 0x80000000u)]
    [InlineData(true, 0x00800001u, 0x00800001u)]
    [InlineData(true, 0x7fc00000u, 0x3f800000u)]
    [InlineData(false, 0x00800000u, 0x00000000u)]
    [InlineData(false, 0x80000001u, 0x80000000u)]
    public void Source_handedness_keeps_retained_flushing_and_finite_recovery(bool raw, uint source, uint published)
    {
        var fixture = new CoverageCarryFailureFixture();
        if (raw)
        {
            fixture.RawHole(handedness: source, publishedHandedness: published);
            Assert.Equal(fixture.Expected, fixture.Current);
            return;
        }
        fixture.SkinAndCancellingTransport(1, source, published);
        fixture.Publish();
        fixture.AssertCoveredDirections();
    }
}
