namespace KhaozEngine.Gpu;

/// <summary>A borrowed token for a GPU object owned by the provider.</summary>
internal interface INativeGpuToken
{
    ulong NativeToken { get; }
}
