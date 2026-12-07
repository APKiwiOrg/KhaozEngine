namespace KhaozEngine.Gpu.Metal.Internal;

internal sealed partial class MetalCommandList : IMetalAttachmentClearDiagnostics
{
    MetalAttachmentClearObservation IMetalAttachmentClearDiagnostics.ReadAttachmentClears(uint? colour)
        => Passes.ReadAttachmentClears(colour);
}
