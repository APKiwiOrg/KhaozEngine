using System;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    bool _preparedCounts;

    // The grid holds the counts of the recorded frame alone, so the request ends only once that frame is recorded.
    void ArmNativeTemporalCounts(in khaoz_render_temporal_diagnostics recorded)
    {
        if (!_preparedCounts) return;
        _preparedCounts = false;
        _temporalCountsRequested = false;
        _temporalCountsArmed = true;
        _countsDisplayWidth = recorded.display_width;
        _countsDisplayHeight = recorded.display_height;
    }

    // Published at the preparation, drawn or not, because the next record can overwrite the grid.
    void HarvestNativeTemporalCounts(NativeSceneRenderer native)
    {
        if (!_temporalCountsArmed) return;
        _temporalCountsArmed = false;
        if (!native.TryReadTemporalCounts(out var sampled)) return;
        double scale = (double)_countsDisplayWidth * _countsDisplayHeight / TemporalCountProbe.TotalSamples;
        _countsFrame = sampled.frame_index;
        _countsDisoccluded = Pixels(sampled.disoccluded_samples);
        _countsReactive = Pixels(sampled.reactive_samples);
        _countsClipped = Pixels(sampled.clipped_samples);

        int Pixels(uint samples) => (int)Math.Round(samples * scale);
    }
}
