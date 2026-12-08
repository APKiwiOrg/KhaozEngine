namespace KhaozEngine.Gpu;

/// <summary>Invalidates managed command-list state after recording through the native GPU ABI.</summary>
internal interface IGpuCommandListNativeRecording
{
    void AfterNativeRecording();
}
