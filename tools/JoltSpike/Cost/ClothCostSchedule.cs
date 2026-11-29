using System;
using System.Collections.Generic;

namespace JoltSpike.Cost;

internal sealed record ClothCostSchedule(int RateHz, int HoldFrames, int SettleFrames, int WarmFrames, int ObservedFrames)
{
    internal int FirstObservedFrame => SettleFrames + WarmFrames + 1;
    internal int LastFrame => FirstObservedFrame + ObservedFrames - 1;

    internal static ClothCostSchedule Archived(in ClothCostRecipe recipe, int rate) =>
        new(rate, 4 * rate, recipe.SettleFrames, recipe.WarmFrames, recipe.ReferenceFrames);

    internal static ClothCostSchedule Smoke(int rate, int warmFrames, int observedFrames) =>
        new(rate, 0, 0, warmFrames, observedFrames);

    internal static int CrowdPoseFrame(ClothFramePlan frame) =>
        frame.Phase is "handoff" or "replacement" ? frame.Frame - 1 : frame.Frame;

    internal double PoseSeconds(int frame) => (double)Math.Max(0, frame - HoldFrames) / RateHz;

    internal IEnumerable<ClothFramePlan> Frames(IReadOnlyList<ClothFramePlan> transitions)
    {
        int transitionStart = LastFrame - transitions.Count + 1;
        for (int frame = 0; frame <= LastFrame; frame++)
        {
            if (frame >= transitionStart)
                yield return transitions[frame - transitionStart] with { Frame = frame };
            else
                yield return new(frame >= FirstObservedFrame ? "steady" : frame <= SettleFrames ? "settle" : "warm",
                    frame, 0, 1);
        }
    }

    internal static int[] WearerCounts(int ceiling)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ceiling);
        var counts = new List<int>();
        for (int count = 1; count < ceiling; count = count > ceiling / 2 ? ceiling : count * 2)
            counts.Add(count);
        counts.Add(ceiling);
        return counts.ToArray();
    }
}
