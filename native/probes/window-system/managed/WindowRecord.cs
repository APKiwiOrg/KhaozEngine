using System.Collections.Generic;

namespace KhaozEngine.Probes.VulkanWindow;

sealed record ClosingPresent(ulong Presents, int? DriverResult);

/// <summary>What one opened window reported about itself, its device and its close.</summary>
class WindowRecord
{
    public string? ActualProvider { get; set; }
    public bool Pinned { get; set; }
    public string? WindowKind { get; set; }
    public int WindowHandleTag { get; set; }
    public string? WindowHost { get; set; }
    public string? WindowRoute { get; set; }
    public ClosingPresent? LastPresent { get; set; }
    public bool Closed { get; set; }
    public bool? WindowGone { get; set; }
    public object? Validation { get; set; }
    public List<CapturedFrame> Frames { get; } = [];
}
