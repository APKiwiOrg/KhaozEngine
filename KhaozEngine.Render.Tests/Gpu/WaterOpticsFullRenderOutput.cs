using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using KhaozEngine.Imaging;
using static KhaozEngine.Tests.Gpu.WaterOpticsTriangleFullRenderScene;

namespace KhaozEngine.Tests.Gpu;

internal sealed class WaterOpticsFullRenderOutput
{
    readonly string? _root = Environment.GetEnvironmentVariable("KE_WATER_OPTICS_OUTPUT") is { Length: > 0 } root
        ? root : null;

    internal bool Enabled => _root is not null;

    internal void WriteMetrics<T>(string backend, string name, T metrics)
    {
        if (_root is null) return;
        File.WriteAllText(Path.Combine(_root, backend, name + ".json"),
            JsonSerializer.Serialize(metrics, new JsonSerializerOptions { WriteIndented = true }));
    }

    internal void WriteImage(string backend, string name, WaterOpticsImage image)
    {
        if (_root is null) return;
        string directory = Path.Combine(_root, backend);
        Directory.CreateDirectory(directory);
        PngWriter.Save(Path.Combine(directory, name + ".png"), image.Rgba, Size, Size);
    }

    internal void WriteCapture(WaterOpticsTriangleFullRenderScene scene, WaterOpticsFullCapture capture, string? label)
    {
        if (_root is null) return;
        string name = label ?? capture.Mode.ToString();
        WriteImage(scene.Backend, name, capture.Image);
        string directory = Path.Combine(_root, scene.Backend);
        File.WriteAllText(Path.Combine(directory, name + ".json"), JsonSerializer.Serialize(new
        {
            scene.Backend,
            scene.DeviceName,
            Width = Size,
            Height = Size,
            Mode = capture.Mode.ToString(),
            capture.MaximumBinOccupancy,
            scene.SupportsTimestamps,
            scene.SupportsCompletedFrameTail,
            scene.DeviceCreationMs,
            scene.SceneConstructionIncludingShaderCompilationMs,
            scene.FieldConstructionAndUploadMs,
            capture.ColdFrame,
            capture.WarmFrame,
            PerWaterPassGpuMs = (double?)null,
            PerWaterPassLimitation = "Scene3D exposes no per-water GPU bracket. CompletedFrameGpuMs covers the complete frame, not a water-only interval.",
            FramesRendered = 2,
            WarmupFrames = 1,
            MeasuredFrames = 1,
            FieldOrigin = new[] { -6f, 0f, -6f },
            FieldSize = new[] { 12f, 12f },
            WaterHalfExtents = new[] { 3.75f, 2.75f },
            FeatherMetres,
            capture.Image.Samples,
            scene.OpticalStats
        }, new JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));
    }

    internal void WriteContactSheet(string backend, IEnumerable<WaterOpticsFullCapture> captures, WaterOpticsFullCapture? fresh = null)
    {
        if (_root is null) return;
        string directory = Path.Combine(_root, backend);
        const int columns = 3, rows = 2;
        var rgba = new byte[columns * rows * Size * Size * 4];
        var names = new List<string>();
        void Add(WaterOpticsFullCapture capture, string name)
        {
            int index = names.Count;
            names.Add(name);
            for (int y = 0; y < Size; y++)
                Buffer.BlockCopy(capture.Image.Rgba, y * Size * 4, rgba,
                    (((index / columns) * Size + y) * columns * Size + (index % columns) * Size) * 4, Size * 4);
        }
        foreach (WaterOpticsFullCapture capture in captures) Add(capture, capture.Mode.ToString());
        if (fresh is not null) Add(fresh, "Fresh Triangles32");
        Directory.CreateDirectory(directory);
        PngWriter.Save(Path.Combine(directory, "contactsheet.png"), rgba, columns * Size, rows * Size);
        File.WriteAllText(Path.Combine(directory, "contactsheet-order.json"), JsonSerializer.Serialize(names));
    }
}
