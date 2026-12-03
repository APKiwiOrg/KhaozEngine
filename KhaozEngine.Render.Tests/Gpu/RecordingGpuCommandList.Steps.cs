using System.Collections.Generic;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

internal sealed partial class RecordingGpuCommandList
{
    /// <summary>A draw with its output and leading sets, or a whole-texture copy with its destination.</summary>
    internal readonly record struct Step(IGpuFramebuffer? Framebuffer, IGpuTexture? CopyDestination,
        IGpuPipeline? Pipeline = null, IGpuResourceSet? Set0 = null, IGpuResourceSet? Set1 = null, IGpuResourceSet? Set2 = null);

    /// <summary>Every draw and whole-texture copy in record order while set. Null by default, and kept by Clear.</summary>
    internal List<Step>? Steps { get; set; }

    void NoteDrawStep()
    {
        if (Steps is null) return;
        Steps.Add(new Step(FramebufferBindings.Count > 0 ? FramebufferBindings[^1] : null, null,
            _currentPipeline, _graphicsSets.GetValueOrDefault(0u).Set,
            _graphicsSets.GetValueOrDefault(1u).Set, _graphicsSets.GetValueOrDefault(2u).Set));
    }

    void NoteCopyStep(IGpuTexture destination) => Steps?.Add(new Step(null, destination));
}
