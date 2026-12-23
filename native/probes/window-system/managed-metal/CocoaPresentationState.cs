using System.Runtime.InteropServices;

namespace KhaozEngine.Probes.MetalWindow;

[StructLayout(LayoutKind.Sequential)]
readonly record struct CocoaPresentationState(ulong OcclusionState, double SampledAt, uint Sampled, uint OcclusionVisible,
    uint HasScreen, uint DisplayId, uint AppActive, uint KeyWindow, uint WindowVisible)
{
    internal bool CanObservePresentation => Sampled != 0 && OcclusionVisible != 0 && HasScreen != 0;

    /// <summary>Whether the window is in the state Gate 3 requires of a settle sample. macOS activates an app some time after it asks.</summary>
    internal bool QualifiesSettle => CanObservePresentation && WindowVisible != 0 && AppActive != 0 && KeyWindow != 0;
}
