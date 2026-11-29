using System.Collections.Generic;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

internal sealed partial class RecordingGpuCommandList
{
    /// <summary>One draw and the framebuffer it wrote, or one whole-texture copy and its destination.</summary>
    internal readonly record struct Step(IGpuFramebuffer? Framebuffer, IGpuTexture? CopyDestination);

    /// <summary>Every draw and whole-texture copy in record order while set. Null by default, and kept by Clear.</summary>
    internal List<Step>? Steps { get; set; }

    void NoteDrawStep() => Steps?.Add(new Step(FramebufferBindings.Count > 0 ? FramebufferBindings[^1] : null, null));

    void NoteCopyStep(IGpuTexture destination) => Steps?.Add(new Step(null, destination));
}
