using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed partial class TileWorldViewWaterOpticsTriangleTests
{
    [Fact]
    [Trait("Category", "Diagnostic")]
    [Trait("Issue", "2423")]
    public void ReportsLongestDrawOfASlopedWaterPromotion()
    {
        TileWorldDocument doc = Doc(Origin, East);
        for (int z = 1; z < 63; z++)
            for (int x = 1; x < 76; x++)
            {
                doc.SetUnderlay(x, z, 0, x is >= 4 and < 64 && z is >= 4 and < 60
                    ? TileRenderTestData.Water : TileRenderTestData.Grass);
                doc.SetCornerHeightCm(x, z, 0, (short)(((x * 3 + z * 5 + (x + z) % 5) % 57) - 30));
            }
        var scene = new RecordingTileWorldScene { OpticalPadding = 1f };
        var dispatcher = new ManualTileBuildDispatcher();
        using var view = View(scene, doc, dispatcher: dispatcher);
        view.LoadRegion(East);
        view.LoadRegion(Origin, TileRegionResidencyState.Decor);
        view.SettleForCapture(Origin);
        Vector3 focus = new(63.5f, 0f, -32f);
        view.Draw(focus);
        Assert.NotEmpty(scene.TriangleFields);

        long[] phases = new long[Enum.GetValues<TileWaterPublicationPhase>().Length];
        view.WaterPhaseMeasured = (phase, elapsed, _) => phases[(int)phase] += elapsed;
        view.LoadRegion(Origin, TileRegionResidencyState.Gameplay);
        var frames = new List<(double Draw, double Capture, double Comparison, double Upload)>();
        for (int turn = 0; turn < 4 && view.TrackedProfileBuilds > 0; turn++)
        {
            dispatcher.RunAll();
            Array.Clear(phases);
            scene.ClearFrame();
            long start = Stopwatch.GetTimestamp();
            view.Draw(focus);
            frames.Add((Milliseconds(Stopwatch.GetTimestamp() - start),
                Milliseconds(phases[(int)TileWaterPublicationPhase.Capture]),
                Milliseconds(phases[(int)TileWaterPublicationPhase.Comparison]),
                Milliseconds(phases[(int)TileWaterPublicationPhase.Upload])));
            if (view.AcceptedGroundSurface(Origin, 0)?.Lod == TileGroundLod.Full) break;
        }

        Assert.Equal(TileGroundLod.Full, view.AcceptedGroundSurface(Origin, 0)?.Lod);
        Assert.NotEmpty(scene.TriangleFields);
        var longest = frames.MaxBy(frame => frame.Draw);
        double rest = longest.Draw - longest.Capture - longest.Comparison - longest.Upload;
        _output.WriteLine($"Longest Draw over {frames.Count} frames was {longest.Draw:F3} ms wall time " +
            $"(capture {longest.Capture:F3}, comparison {longest.Comparison:F3}, upload {longest.Upload:F3}, rest {rest:F3}).");
    }

    static double Milliseconds(long ticks) => ticks * 1000d / Stopwatch.Frequency;
}
