namespace KhaozEngine.Gpu.Internal;

/// <summary>A window device that counts the frames it gave to the window system.</summary>
internal interface IGpuPresentCount
{
    ulong Presents { get; }
}
