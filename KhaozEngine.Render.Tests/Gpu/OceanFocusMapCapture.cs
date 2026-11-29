using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Resolves the ocean textures bound to storage dispatches and water draws in a recorded frame.</summary>
internal sealed class OceanFocusMapCapture
{
    sealed record MapBinding(int Index, GpuResourceKind Kind);
    sealed record MapResource(IGpuTexture Texture, GpuResourceKind Kind);
    sealed record MapSetSlot(uint Slot);

    readonly ConditionalWeakTable<IGpuResourceLayout, MapBinding> _layouts = new();
    readonly ConditionalWeakTable<IGpuResourceSet, MapResource> _sets = new();
    readonly ConditionalWeakTable<IGpuPipeline, MapSetSlot> _samplePipelines = new();

    internal IGpuDevice Observe(IGpuDevice device) => new ShaderOverrideGpuDevice(device, static source => source,
        layoutCreated: NoteLayout, setCreated: NoteSet, pipelineCreated: NotePipeline);

    void NoteLayout(GpuResourceLayoutDescription description, IGpuResourceLayout layout)
    {
        var elements = description.Elements ?? [];
        int index = Array.FindIndex(elements, element => element.Name == "OceanMap");
        if (index >= 0)
            _layouts.Add(layout, new(index, elements[index].Kind));
    }

    void NoteSet(GpuResourceSetDescription description, IGpuResourceSet set)
    {
        if (_layouts.TryGetValue(description.Layout, out var binding) && description.Resources[binding.Index] is IGpuTexture map)
            _sets.Add(set, new(map, binding.Kind));
    }

    void NotePipeline(GpuPipelineDescription description, IGpuPipeline pipeline)
    {
        int slot = Array.FindIndex(description.ResourceLayouts ?? [], layout =>
            _layouts.TryGetValue(layout, out var binding) && binding.Kind == GpuResourceKind.TextureReadOnly);
        if (slot >= 0)
            _samplePipelines.Add(pipeline, new((uint)slot));
    }

    internal IGpuTexture?[] SampledBy(RecordingGpuCommandList commands)
    {
        var sampled = new List<IGpuTexture?>();
        foreach (var draw in commands.Bindings)
        {
            if (draw.Pipeline is null || !_samplePipelines.TryGetValue(draw.Pipeline, out var slot)) continue;
            sampled.Add(draw.Sets.TryGetValue(slot.Slot, out var bound)
                && _sets.TryGetValue(bound.Set, out var map) && map.Kind == GpuResourceKind.TextureReadOnly
                ? map.Texture : null);
        }
        return sampled.ToArray();
    }

    internal IGpuTexture[] StorageOutputsOf(RecordingGpuCommandList commands) => commands.ComputeBindings
        .SelectMany(dispatch => dispatch.Sets.Values)
        .Select(bound => _sets.TryGetValue(bound.Set, out var map) && map.Kind == GpuResourceKind.TextureReadWrite ? map.Texture : null)
        .OfType<IGpuTexture>().Distinct<IGpuTexture>(ReferenceEqualityComparer.Instance).ToArray();
}
