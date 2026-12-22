using System;
using System.Collections.Generic;

namespace KhaozEngine.Probes.VulkanWindow;

sealed record GenerationCost(string Step, ulong Generations, ulong Frames);

/// <summary>Charges every swapchain generation of an SDL candidate window to the step that caused it.</summary>
sealed class GenerationLedger(ulong generation, ulong presents, List<GenerationCost> costs)
{
    const ulong SettleFrames = 30;
    ulong _generation = generation;
    ulong _presents = presents;
    ulong _settledAt;
    string _step = "";

    internal void Begin(string step, ulong presents) => (_step, _settledAt) = (step, presents + SettleFrames);

    internal bool Settle(ulong generation, ulong presents)
    {
        if (presents < _settledAt) return false;
        var cost = new GenerationCost(_step, generation - _generation, presents - _presents);
        costs.Add(cost);
        Console.WriteLine($"generation-cost={cost.Step} generations={cost.Generations} frames={cost.Frames}");
        (_generation, _presents) = (generation, presents);
        if (cost.Step != "restored") return true;
        Begin("idle", presents);
        return false;
    }
}
