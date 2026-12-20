using KhaozEngine.Probes.WindowSystem;

namespace KhaozEngine.Probes.VulkanWindow;

sealed record CapturedFrame : CapturedPixels
{
    internal CapturedFrame(CapturedPixels pixels) : base(pixels) { }

    public string? Present { get; set; }
    public int? DriverResult { get; set; }
    public int? PresentMode { get; set; }
    public int[]? SupportedPresentModes { get; set; }
    public ulong Generation { get; set; }
}
