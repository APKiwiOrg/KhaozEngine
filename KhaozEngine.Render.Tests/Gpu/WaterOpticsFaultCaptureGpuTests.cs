using System;
using System.IO;
using System.Numerics;
using System.Text.Json;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GpuTimingSensitive")]
public sealed class WaterOpticsFaultCaptureGpuTests(WaterOpticsFaultControls controls) : IClassFixture<WaterOpticsFaultControls>
{
    [GpuTheory]
    [Trait("Category", "Diagnostic")]
    [Trait("Issue", "2337")]
    [InlineData(WaterOpticsDiagnosticState.Nominal)]
    [InlineData(WaterOpticsDiagnosticState.Legacy)]
    [InlineData(WaterOpticsDiagnosticState.Opaque)]
    [InlineData(WaterOpticsDiagnosticState.PriorBilinearBinding)]
    [InlineData(WaterOpticsDiagnosticState.TriangleAtlasInBilinearProgram)]
    [InlineData(WaterOpticsDiagnosticState.TriangleAtlasWithBilinearTexels)]
    [InlineData(WaterOpticsDiagnosticState.ThirtyTwoCandidates)]
    [InlineData(WaterOpticsDiagnosticState.ThirtyTwoAtlasWithTwoCandidates)]
    [InlineData(WaterOpticsDiagnosticState.ThirtyTwoAtlas)]
    [InlineData(WaterOpticsDiagnosticState.ZeroCandidates)]
    [InlineData(WaterOpticsDiagnosticState.ZeroCandidateOrdinals)]
    [InlineData(WaterOpticsDiagnosticState.ZeroFirstDepthOfLastCandidate)]
    [InlineData(WaterOpticsDiagnosticState.ZeroTriangleDepths)]
    [InlineData(WaterOpticsDiagnosticState.UnuploadedAtlas)]
    [InlineData(WaterOpticsDiagnosticState.Clipmap)]
    public void CaptureForcedOpticsState(WaterOpticsDiagnosticState state)
    {
        var fixture = controls.Fixture;
        var (dry, control) = controls.Images;
        fixture.PrepareDiagnosticField(state);
        WaterOpticsImage single = fixture.CaptureDiagnostic(WaterOpticsFullRenderMode.Triangles2, $"FaultSingle-{state}", state);
        WaterGridMode grid = state == WaterOpticsDiagnosticState.Clipmap ? WaterGridMode.Clipmap : WaterGridMode.CameraFocused;
        WaterOpticsImage mixed = fixture.CaptureDiagnostic(WaterOpticsFullRenderMode.Triangles2, $"FaultMixed-{state}", state, grid);
        File.WriteAllText(Path.Combine(fixture.DirectoryPath, $"FaultMetrics-{state}.json"), JsonSerializer.Serialize(new
        {
            State = state.ToString(),
            Renderer = fixture.DiagnosticRenderer,
            Wet = Coverage(single, dry, "wet"),
            Object = Coverage(single, dry, "object"),
            Coverage = Coverage(single, dry, "coverage"),
            Feather = Coverage(single, dry, "feather"),
            Mixed = WaterOpticsTriangleFullRenderGpuTests.MaximumRgbDifference(mixed, control)
        }));
    }

    static float Coverage(WaterOpticsImage actual, WaterOpticsImage opaque, string probe)
    {
        Vector3 background = opaque.Sample(probe);
        Vector3 direction = WaterOpticsTriangleFullRenderScene.WaterRgb - background;
        return Vector3.Dot(actual.Sample(probe) - background, direction) / direction.LengthSquared();
    }
}

public sealed class WaterOpticsFaultControls : IDisposable
{
    internal WaterOpticsTriangleFullRenderScene Fixture { get; } = new();
    (WaterOpticsImage Dry, WaterOpticsImage MixedBilinear)? _images;

    internal (WaterOpticsImage Dry, WaterOpticsImage MixedBilinear) Images => _images ??= (
        Fixture.CaptureDiagnostic(WaterOpticsFullRenderMode.Opaque, "FaultControl-Opaque"),
        Fixture.CaptureDiagnostic(WaterOpticsFullRenderMode.Triangles2, "FaultControl-MixedBilinear",
            grid: WaterGridMode.CameraFocused, bilinearControl: true));

    public void Dispose() => Fixture.Dispose();
}
