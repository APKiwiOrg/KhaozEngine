namespace KhaozEngine.Gpu.Internal;

/// <summary>A window device that can apply its host's pending size and visibility without presenting.</summary>
internal interface IGpuWindowHostResume
{
    void ResumePresentation();
}
