using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Imaging;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Rendering;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

internal sealed class WaterOpticsFailureEvidence(Scene3D scene, IGpuDevice device, WaterOpticsHandle handle,
    WaterOpticsTriangleField atlas, IGpuTexture? managedTexture)
{
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true };

    internal static void Retain(WaterOpticsTriangleFullRenderScene fixture, ITestOutputHelper output,
        string test, string scenario, WaterOpticsFullRenderMode mode, WaterOpticsImage actual,
        WaterOpticsImage control, WaterOpticsDrawObservation? draw, string[] waterDrawOrder, object metrics,
        Exception assertion, WaterOpticsDrawObservation? controlDraw = null, WaterOpticsImage? opaque = null)
    {
        try
        {
            string directory = Path.Combine(GoldenCompare.EvidenceDir(), $"water-optics-{scenario}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            fixture.FailureEvidence(mode).Write(directory, output, test, scenario, actual, control, draw,
                controlDraw, opaque, waterDrawOrder, metrics, assertion, fixture.TestOrder);
        }
        catch (Exception error)
        {
            Report(output, $"Water optics evidence capture failed: {error.Message}");
        }
    }

    void Write(string directory, ITestOutputHelper output, string test, string scenario, WaterOpticsImage actual,
        WaterOpticsImage control, WaterOpticsDrawObservation? draw, WaterOpticsDrawObservation? controlDraw, WaterOpticsImage? opaque,
        string[] waterDrawOrder, object metrics, Exception assertion, IReadOnlyList<string> testOrder)
    {
        var errors = new List<string>();
        void Attempt(string part, Action write)
        {
            try { write(); }
            catch (Exception error)
            {
                string message = $"Water optics evidence ({part}) failed: {error.Message}";
                errors.Add(message);
                Report(output, message);
            }
        }

        Attempt("failed image", () => SavePng(directory, "failed", actual));
        Attempt("control image", () => SavePng(directory, "control", control));
        if (opaque is not null) Attempt("opaque image", () => SavePng(directory, "opaque", opaque));
        var atlasEvidence = new WaterOpticsAtlasEvidence(atlas);
        Attempt("uploaded atlas", () => atlasEvidence.WriteUploaded(directory));
        Attempt("GPU atlas", () => atlasEvidence.WriteReadback(directory, ReadAtlas()));
        object? failedConstants = null, controlConstants = null;
        Attempt("failed draw constants", () => failedConstants = WriteConstants(directory, "failed", draw));
        if (controlDraw is not null)
            Attempt("control draw constants", () => controlConstants = WriteConstants(directory, "control", controlDraw));
        File.WriteAllText(Path.Combine(directory, "failure.json"), JsonSerializer.Serialize(new
        {
            Test = test,
            Scenario = scenario,
            Renderer = draw?.Renderer?.ToString() ?? scene.LastFrameRenderer?.ToString(),
            Backend = device.Backend.ToString(),
            Adapter = device.Capabilities.DeviceName,
            Device = device.GetType().Name,
            Driver = Driver(),
            HostOs = RuntimeInformation.OSDescription,
            Processor = ProcessorFacts.Read(),
            ProcessId = Environment.ProcessId,
            TestsStartedInThisFixture = testOrder,
            WaterQueueOrder = waterDrawOrder,
            FailedFrame = draw?.FrameIndex,
            ControlFrame = controlDraw?.FrameIndex,
            OriginalAssertion = assertion.Message,
            Metrics = metrics,
            ProbePixels = actual.Samples,
            Atlas = atlasEvidence.Description,
            AtlasReadbackScope = "Retained scene texture after the draw. The fragment descriptor is unavailable.",
            Constants = new { FailedDraw = failedConstants, ControlDraw = controlConstants },
            CaptureErrors = errors,
        }, Json));
        Report(output, $"Water optics evidence: {directory}");
    }

    static object WriteConstants(string directory, string label, WaterOpticsDrawObservation? draw)
    {
        if (draw is null) return new { Source = "Unavailable", Reason = "No draw observation was retained." };
        bool native = draw.Renderer == RendererKind.Native;
        string source = native
            ? "CPU frame packet with the water submission records. The native renderer packs its shader constants downstream."
            : "CPU packed water uniform slots. Each slot is addressed by plane queue index.";
        if (draw.CpuConstants is { Length: > 0 } cpu)
            File.WriteAllBytes(Path.Combine(directory, $"{label}-cpu-{(native ? "frame-packet" : "uniforms")}.bin"), cpu);
        else source = "The CPU constants were unavailable.";
        string reason = native ? "The native renderer's bound shader constants are not exposed."
            : "The bound backend uniform segment at draw time is not exposed through the buffer API.";
        return new
        {
            Source = source,
            GpuReadbackUnavailable = reason,
            draw.PlaneCount,
            ManagedSlotBytes = draw.Renderer == RendererKind.Managed ? (uint?)WaterRenderer.SlotBytes : null
        };
    }

    string Driver()
    {
        if (device is VulkanGpuDevice { DiagnosticAdapterIdentity: { } identity })
            return FormattableString.Invariant($"VkPhysicalDeviceProperties.driverVersion={identity.DriverVersion}");
        if (device is not IGpuDeviceDiagnosticConfiguration diagnostics) return "Unavailable";
        try { return diagnostics.DiagnosticConfiguration.Driver; }
        catch (Exception error) { return $"Unavailable: {error.Message}"; }
    }

    byte[] ReadAtlas()
    {
        int width = atlas.TextureWidth, height = atlas.TextureHeight;
        int rowBytes = checked(width * sizeof(float));
        var bytes = new byte[checked(rowBytes * height)];
        if (scene.LastFrameRenderer == RendererKind.Native)
        {
            scene.ReadNativeWaterOptics(handle, bytes);
            return bytes;
        }

        IGpuTexture source = managedTexture ?? throw new InvalidOperationException("The managed R32 atlas upload was not observed.");
        using IGpuTexture staging = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            (uint)width, (uint)height, GpuPixelFormat.R32Float, GpuTextureUsage.Staging));
        using IGpuCommandList commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(ReadAtlas))) commands.CopyTexture(source, staging);
        device.Submit(commands);
        device.WaitForIdle();
        MappedData map = device.Map(staging, GpuMapMode.Read);
        try
        {
            for (int row = 0; row < height; row++)
                Marshal.Copy(map.Data + checked(row * (int)map.RowPitch), bytes, row * rowBytes, rowBytes);
        }
        finally { device.Unmap(staging); }
        return bytes;
    }

    static void SavePng(string directory, string label, WaterOpticsImage image) =>
        PngWriter.Save(Path.Combine(directory, label + ".png"), image.Rgba, image.Width, image.Height);

    static void Report(ITestOutputHelper output, string line)
    {
        try { output.WriteLine(line); }
        catch (Exception)
        {
            try { Console.Error.WriteLine(line); }
            catch (Exception) { }
        }
    }
}
