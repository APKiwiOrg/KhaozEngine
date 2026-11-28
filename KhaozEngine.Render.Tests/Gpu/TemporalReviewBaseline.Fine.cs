using System.Collections.Generic;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

internal static partial class TemporalReviewBaseline
{
    // Fine's rows where it measures outside Display's control for the device class: Display's figures for each metric
    // Fine meets, Fine's own value for the rest. On the panning diagonals Fine's raw change follows the reference's
    // change closer.
    static readonly Dictionary<(string Device, string Kind, string Name), TemporalReviewFigures> FineBefore = new()
    {
        [("hardware", "diagonal", "Native 30deg 10h pan0.3")] = new(0.009083, 0.004690, 0.004849, 0.007189),
        [("hardware", "diagonal", "Native 30deg 2h pan0.3")] = new(0.002823, 0.001410, 0.001217, 0.001929),
        [("hardware", "diagonal", "Native 30deg 5h pan0.3")] = new(0.004928, 0.002475, 0.002487, 0.003716),
        [("hardware", "diagonal", "Native 45deg 10h pan0.3")] = new(0.011356, 0.004527, 0.008611, 0.010600),
        [("hardware", "diagonal", "Native 45deg 2h pan0.3")] = new(0.003272, 0.001443, 0.001943, 0.002513),
        [("hardware", "diagonal", "Native 45deg 5h pan0.3")] = new(0.006099, 0.002435, 0.004393, 0.005409),
        [("hardware", "diagonal", "Quality 30deg 10h pan0.3")] = new(0.018769, 0.006734, 0.009143, 0.012444),
        [("hardware", "diagonal", "Quality 30deg 2h pan0.3")] = new(0.004780, 0.001590, 0.001985, 0.002704),
        [("hardware", "diagonal", "Quality 30deg 5h pan0.3")] = new(0.009811, 0.003417, 0.004616, 0.006273),
        [("hardware", "diagonal", "Quality 45deg 10h pan0.3")] = new(0.022962, 0.006024, 0.014944, 0.017454),
        [("hardware", "diagonal", "Quality 45deg 2h pan0.3")] = new(0.005485, 0.001647, 0.003127, 0.003729),
        [("hardware", "diagonal", "Quality 45deg 5h pan0.3")] = new(0.011530, 0.003346, 0.007445, 0.008811),
        // WARP, hosted run 46163068231: Fine's measured raw change, the other figures Display's WARP row's.
        [("WARP", "diagonal", "Native 30deg 10h pan0.3")] = new(0.009083, 0.004690, 0.004849, 0.007189),
        [("WARP", "diagonal", "Native 30deg 2h pan0.3")] = new(0.002818, 0.001410, 0.001216, 0.001929),
        [("WARP", "diagonal", "Native 30deg 5h pan0.3")] = new(0.004927, 0.002471, 0.002486, 0.003716),
        [("WARP", "diagonal", "Native 45deg 10h pan0.3")] = new(0.011350, 0.004523, 0.008610, 0.010600),
        [("WARP", "diagonal", "Native 45deg 2h pan0.3")] = new(0.003265, 0.001437, 0.001942, 0.002513),
        [("WARP", "diagonal", "Native 45deg 5h pan0.3")] = new(0.006092, 0.002429, 0.004392, 0.005409),
        [("WARP", "diagonal", "Quality 30deg 10h pan0.3")] = new(0.018765, 0.006731, 0.009141, 0.012444),
        [("WARP", "diagonal", "Quality 30deg 2h pan0.3")] = new(0.004778, 0.001590, 0.001986, 0.002704),
        [("WARP", "diagonal", "Quality 30deg 5h pan0.3")] = new(0.009815, 0.003414, 0.004616, 0.006273),
        [("WARP", "diagonal", "Quality 45deg 10h pan0.3")] = new(0.022957, 0.006016, 0.014943, 0.017454),
        [("WARP", "diagonal", "Quality 45deg 2h pan0.3")] = new(0.005471, 0.001643, 0.003125, 0.003729),
        [("WARP", "diagonal", "Quality 45deg 5h pan0.3")] = new(0.011523, 0.003342, 0.007444, 0.008811),
        // Lavapipe, hosted run 46163068231: Fine's measured raw change, the other figures Display's lavapipe row's.
        [("lavapipe", "diagonal", "Native 30deg 10h pan0.3")] = new(0.009069, 0.004689, 0.004846, 0.007189),
        [("lavapipe", "diagonal", "Native 30deg 2h pan0.3")] = new(0.002810, 0.001410, 0.001215, 0.001929),
        [("lavapipe", "diagonal", "Native 30deg 5h pan0.3")] = new(0.004916, 0.002471, 0.002483, 0.003716),
        [("lavapipe", "diagonal", "Native 45deg 10h pan0.3")] = new(0.011340, 0.004522, 0.008607, 0.010600),
        [("lavapipe", "diagonal", "Native 45deg 2h pan0.3")] = new(0.003260, 0.001437, 0.001941, 0.002513),
        [("lavapipe", "diagonal", "Native 45deg 5h pan0.3")] = new(0.006086, 0.002429, 0.004391, 0.005409),
        [("lavapipe", "diagonal", "Quality 30deg 10h pan0.3")] = new(0.018739, 0.006735, 0.009136, 0.012444),
        [("lavapipe", "diagonal", "Quality 30deg 2h pan0.3")] = new(0.004764, 0.001589, 0.001984, 0.002704),
        [("lavapipe", "diagonal", "Quality 30deg 5h pan0.3")] = new(0.009793, 0.003416, 0.004612, 0.006273),
        [("lavapipe", "diagonal", "Quality 45deg 10h pan0.3")] = new(0.022945, 0.006018, 0.014940, 0.017454),
        [("lavapipe", "diagonal", "Quality 45deg 2h pan0.3")] = new(0.005466, 0.001643, 0.003123, 0.003729),
        [("lavapipe", "diagonal", "Quality 45deg 5h pan0.3")] = new(0.011513, 0.003341, 0.007442, 0.008811),
    };

    // Fine reads its own row where it has one, and Display's control everywhere else.
    static bool TryGetBaseline(string device, string kind, string name, TemporalHistoryDetail detail,
        out TemporalReviewFigures before)
    {
        if (detail == TemporalHistoryDetail.Fine && FineBefore.TryGetValue((device, kind, name), out before)) return true;
        return kind == "rim" ? TemporalShadowFilterBaseline.TryGetValue(device, name, out before)
            : Before.TryGetValue((device, kind, name), out before);
    }
}
