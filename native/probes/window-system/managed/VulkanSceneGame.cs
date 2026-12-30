using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using KhaozEngine.Game;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Probes.WindowSystem;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Windowing;

namespace KhaozEngine.Probes.VulkanWindow;

sealed class VulkanSceneGame(GameAppOptions options, RendererKind renderer, SceneSmokeReceipt receipt, string receiptPath)
    : WindowSceneGame(options, renderer, HasPresented, CaptureName)
{
    readonly long _start = Stopwatch.GetTimestamp();
    khaoz_gpu_presentation_snapshot_v2 _before;

    CppGpuWindowDevice Vulkan => (CppGpuWindowDevice)Device;

    static bool HasPresented(IGpuDevice device) => ((CppGpuWindowDevice)device).ReadPresentation().presents != 0;

    static string? CaptureName(int index) => index is 40 or 45 or 50 or 85 or 100 or 115
        ? index.ToString(CultureInfo.InvariantCulture) : null;

    protected override void OnUpdate(float dt)
    {
        ObservePresent();
        base.OnUpdate(dt);
    }

    protected override void OnRenderWorld(Frame frame)
    {
        _before = Vulkan.ReadPresentationObservation();
        base.OnRenderWorld(frame);
    }

    internal void ObservePresent()
    {
        if (RecordedFrame is not { } frame || receipt.SceneFrames.Count != 0 && receipt.SceneFrames[^1].Index == frame.Index)
            return;
        var after = Vulkan.ReadPresentationObservation();
        ulong attempts = after.present_attempts - _before.present_attempts;
        bool drawable = (_before.legacy.flags & (uint)khaoz_gpu_presentation_flag.KHAOZ_GPU_PRESENTATION_DRAWABLE) != 0;
        receipt.SceneFrames.Add(new(frame.Index, SceneSmokeReceipt.RendererName(frame.Renderer),
            SceneSmokeReceipt.RendererName(frame.PreviewRenderer), frame.Digest?.ToString("x16", CultureInfo.InvariantCulture),
            frame.Width, frame.Height, _before.legacy.generation, drawable, attempts,
            after.legacy.presents - _before.legacy.presents, attempts == 0 ? null : after.present_result));
        if (frame.Index % 10 == 0)
            Console.WriteLine($"scene-frame={frame.Index} seconds={(int)Stopwatch.GetElapsedTime(_start).TotalSeconds}");

        if (CaptureName(frame.Index) is not { } name || !Captured.TryGetValue(name, out var pixels)) return;
        string image = $"{Path.GetFileNameWithoutExtension(receiptPath)}-{name}.rgba";
        File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(receiptPath)!, image), pixels.Rgba);
        receipt.Captures.Add(new(frame.Index, pixels.Width, pixels.Height, pixels.SourceFormat?.ToString(), image));
        ReceiptFile.Save(receiptPath, receipt);
    }
}
