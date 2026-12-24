namespace KhaozEngine.Gpu.Metal.Internal;

internal readonly record struct MetalAttachmentClearObservation(
    ulong ConsumedBatches, int Attachment, bool AttachmentPending, bool AnyPending);

internal interface IMetalAttachmentClearDiagnostics
{
    MetalAttachmentClearObservation ReadAttachmentClears(uint? colour = null);
}
