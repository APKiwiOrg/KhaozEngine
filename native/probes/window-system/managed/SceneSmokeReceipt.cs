using System.Collections.Generic;
using KhaozEngine.Render3D;

namespace KhaozEngine.Probes.VulkanWindow;

sealed class SceneSmokeReceipt(RendererKind renderer) : SmokeReceipt("cpp")
{
    public string Renderer { get; } = RendererName(renderer)!;
    public List<SceneDraw> SceneFrames { get; } = [];
    public List<SceneCapture> Captures { get; } = [];

    internal static string? RendererName(RendererKind? renderer) => renderer switch
    {
        RendererKind.Managed => "managed",
        RendererKind.Native => "native",
        _ => null,
    };
}

sealed record SceneDraw(int Index, string? Renderer, string? PreviewRenderer, string? PacketDigest,
    uint Width, uint Height, ulong Generation, bool Drawable, ulong PresentAttempts, ulong Presents, int? PresentResult);

sealed record SceneCapture(int Index, int Width, int Height, string? SourceFormat, string File);
