using System;
using System.Collections.Generic;

namespace KhaozEngine.Gpu.Metal.Internal;

internal sealed class MetalComputeSetAdmission
{
    readonly MetalResourceLayout[] _layouts;
    readonly uint[] _activeSlots;
    readonly MetalShaderIndexTable _table;

    internal MetalComputeSetAdmission(MetalResourceLayout[] layouts, MetalShaderIndexTable table)
    {
        _layouts = layouts;
        _table = table;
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
            {
                RequireSpacesAgree((int)slot, bound.Resources);
                throw Refuse(GpuRecordingStateRefusal.ResourceSetIncompatible, slot, "The bound Metal compute set has a different layout.");
            }
        }
    }

    void RequireSpacesAgree(int slot, ReadOnlySpan<MetalBoundResource> resources)
    {
        for (int binding = 0; binding < resources.Length; binding++)
        {
            if (_table.TryGetIndex(slot, binding, MetalShaderStage.Compute, out MetalIndexTableEntry entry))
                MetalBindRecords.RequireSpaceAgrees(entry, resources[binding], slot, binding, MetalShaderStage.Compute);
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
