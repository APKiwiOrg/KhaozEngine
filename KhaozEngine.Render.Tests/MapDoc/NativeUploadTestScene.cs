using System;
using System.Numerics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;

namespace KhaozEngine.Tests.MapDoc;

internal sealed class NativeUploadTestScene : IDisposable
{
    readonly IGpuTexture _colour;
    readonly IGpuFramebuffer _target;
    internal NativeUploadTestScene(IGpuDevice? device = null)
    {
        Device = new(device ?? new FakeGpuDevice());
        _colour = Device.Factory.CreateTexture(GpuTextureDescription.Texture2D(64, 48,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        _target = Device.Factory.CreateFramebuffer(null, _colour);
        // The native renderer takes the provider's own device, so nothing counts what it uploads. A fake one stays managed.
        var renderer = Device.Inner is INativeGpuToken ? RendererSelection.Resolve(null) : RendererKind.Managed;
        Scene = new(renderer == RendererKind.Native ? Device.Inner : Device, _target.Outputs, renderer: renderer);
        Scene.Post.Starfield = false;
        Scene.Post.RenderWidth = 64;
        Scene.Post.RenderHeight = 48;
        Scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        Scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
        Scene.Camera.Frame(Vector3.Zero, new Vector3(4));
        Device.ResetCounters();
    }
    internal NativeUploadTestDevice Device { get; }
    internal Scene3D Scene { get; }
    internal void Render()
    {
        using var commands = Device.Factory.CreateCommandList();
        Render(commands, commands);
    }
    internal void Render(IGpuCommandList recording, IGpuCommandList submission)
    {
        bool native = Scene.NativeRendererTokenForTests != 0;
        if (native) Scene.PrepareFrame(64, 48);
        else Scene.PrepareFrame();
        // It takes the provider's own list too, never a wrapper that counts.
        Record(native ? submission : recording);
        Device.Submit(submission);
    }
    internal void Record(IGpuCommandList recording)
    {
        using (GpuRecording.Open(Device, recording, "NativeUploadTestScene.Render"))
            Scene.RenderInternal(recording, 64, 48, _target);
    }
    internal byte[] Readback() => GpuReadback.ToRgba(Device, _colour, 64, 48);
    internal byte[] Capture() => SkinnedFixturePreview.Observe(Device.Inner, Scene, 64, 48, () => { Render(); return Readback(); });
    public void Dispose() { Scene.Dispose(); _target.Dispose(); _colour.Dispose(); Device.Dispose(); }
}

internal sealed class NativeUploadTestDevice(IGpuDevice inner) : IGpuDevice
{
    internal IGpuDevice Inner => inner;
    internal long UploadBytes { get; private set; }
    internal long Submissions { get; private set; }
    internal void ResetCounters() { UploadBytes = 0; BufferWrites = 0; TextureWrites = 0; TextureCopies.Clear(); BufferCopies.Clear(); SubmittedLists?.Clear(); }
    /// <summary>Every list a submission accepted, in order, once <see cref="RecordSubmissions"/> turns recording on. A
    /// list whose submission failed is not among them. Off by default, because the allocation tests submit through
    /// this device and must measure nothing of its own.</summary>
    internal List<IGpuCommandList>? SubmittedLists { get; private set; }
    internal void RecordSubmissions() => SubmittedLists ??= new();
    bool _failNextSubmit, _failNextDrain;
    /// <summary>The next submission throws, once, before the list reaches the device.</summary>
    internal void FailNextSubmit() => _failNextSubmit = true;
    /// <summary>The next drain throws, once, after every earlier submission was accepted, as a backend's failed wait
    /// does without losing the device.</summary>
    internal void FailNextDrain() => _failNextDrain = true;
    void Accept()
    {
        if (!_failNextSubmit) return;
        _failNextSubmit = false;
        throw new InvalidOperationException("planned submission failure");
    }
    internal List<(uint X, uint Y, uint Width, uint Mip, byte[] Bytes)> TextureCopies { get; } = new();
    internal Dictionary<IGpuBuffer, byte[]> BufferCopies { get; } = new();
    internal int BufferWrites { get; private set; }
    internal int TextureWrites { get; private set; }
    public GpuBackendKind Backend => inner.Backend;
    public GpuCapabilities Capabilities => inner.Capabilities;
    public IGpuResourceFactory Factory => inner.Factory;
    public IGpuFramebuffer? SwapchainFramebuffer => inner.SwapchainFramebuffer;
    public IGpuSampler PointSampler => inner.PointSampler;
    public IGpuSampler LinearSampler => inner.LinearSampler;
    public bool SyncToVerticalBlank { get => inner.SyncToVerticalBlank; set => inner.SyncToVerticalBlank = value; }
    public void Submit(IGpuCommandList cl) { Accept(); inner.Submit(cl); Submissions++; SubmittedLists?.Add(cl); }
    public void Submit(IGpuCommandList cl, IGpuFence fence) { Accept(); inner.Submit(cl, fence); Submissions++; SubmittedLists?.Add(cl); }
    public void WaitForIdle()
    {
        if (_failNextDrain) { _failNextDrain = false; throw new InvalidOperationException("planned drain failure"); }
        inner.WaitForIdle();
    }
    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, ReadOnlySpan<T> data) where T : unmanaged
    {
        UploadBytes += data.Length * Marshal.SizeOf<T>(); BufferWrites++;
        if (!BufferCopies.TryGetValue(b, out var image)) BufferCopies.Add(b, image = new byte[b.SizeInBytes]);
        MemoryMarshal.AsBytes(data).CopyTo(image.AsSpan(checked((int)offsetBytes)));
        inner.UpdateBuffer(b, offsetBytes, data);
    }
    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, T[] data) where T : unmanaged => UpdateBuffer(b, offsetBytes, (ReadOnlySpan<T>)data);
    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, in T data) where T : unmanaged
    { UploadBytes += Marshal.SizeOf<T>(); BufferWrites++; inner.UpdateBuffer(b, offsetBytes, in data); }
    public void UpdateTexture(IGpuTexture t, byte[] data, uint x, uint y, uint w, uint h) => UpdateTexture(t, data, x, y, w, h, 0, 0);
    public void UpdateTexture(IGpuTexture t, byte[] data, uint x, uint y, uint w, uint h, uint mip, uint layer)
    { UploadBytes += data.Length; TextureWrites++; TextureCopies.Add((x, y, w, mip, (byte[])data.Clone())); inner.UpdateTexture(t, data, x, y, w, h, mip, layer); }
    public MappedData Map(IGpuTexture t, GpuMapMode mode) => inner.Map(t, mode);
    public void Unmap(IGpuTexture t) => inner.Unmap(t);
    public MappedData Map(IGpuBuffer b, GpuMapMode mode) => inner.Map(b, mode);
    public void Unmap(IGpuBuffer b) => inner.Unmap(b);
    public void ResizeSwapchain(uint w, uint h) => inner.ResizeSwapchain(w, h);
    public void Present() => inner.Present();
    public void Dispose() => inner.Dispose();
}
