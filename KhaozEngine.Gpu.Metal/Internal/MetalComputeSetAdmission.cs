using System;
using System.Collections.Generic;

namespace KhaozEngine.Gpu.Metal.Internal;

internal sealed class MetalComputeSetAdmission
{
    readonly MetalResourceLayout[] _layouts;
    readonly uint[] _activeSlots;

    internal MetalComputeSetAdmission(MetalResourceLayout[] layouts, MetalShaderIndexTable table)
    {
        _layouts = layouts;
        var slots = new List<uint>();
        for (int set = 0; set < layouts.Length; set++)
        {
            for (int binding = 0; binding < layouts[set].ElementCount; binding++)
            {
                if (!table.TryGetIndex(set, binding, MetalShaderStage.Compute, out _)) continue;
                slots.Add((uint)set);
                break;
            }
        }
        _activeSlots = slots.ToArray();
    }

    internal void RequireBound(MetalBindRecords records)
    {
        foreach (uint slot in _activeSlots)
        {
            MetalBoundSet bound = records.RecordedSet(slot);
            if (!bound.IsBound)
                throw Refuse(GpuRecordingStateRefusal.ResourceSetNotBound, slot, "A required Metal compute set is unbound.");
            if (!Matches(_layouts[slot].Elements, bound.Layout.Span))
                throw Refuse(GpuRecordingStateRefusal.ResourceSetIncompatible, slot, "The bound Metal compute set has a different layout.");
        }
    }

    static bool Matches(ReadOnlySpan<GpuResourceLayoutElement> expected, ReadOnlySpan<GpuResourceLayoutElement> actual)
    {
        if (expected.Length != actual.Length) return false;
        for (int i = 0; i < expected.Length; i++)
        {
            var left = expected[i];
            var right = actual[i];
            if (left.Kind != right.Kind || left.Stages != right.Stages || left.Dynamic != right.Dynamic) return false;
        }
        return true;
    }

    static GpuRecordingStateException Refuse(GpuRecordingStateRefusal reason, uint slot, string message)
        => new(reason, message)
        {
            Backend = GpuBackendKind.MetalNative,
            Command = nameof(IGpuCommandList.Dispatch),
            Slot = slot,
        };
}
