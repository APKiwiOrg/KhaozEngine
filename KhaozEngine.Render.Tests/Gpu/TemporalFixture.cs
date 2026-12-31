using System;
using System.Diagnostics;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>
/// A real-device <see cref="Scene3D"/> driven frame after frame the way a game drives it: Begin, a deterministic effect
/// clock, the caller's draws, PrepareFrame, one recording into the fixture's own display target, Submit, a drain and
/// the device's frame boundary (<see cref="IGpuDevice.Present"/>, headless here).
/// The internal size follows the display size (<see cref="RenderScale.MatchViewport"/>), the render origin is pinned at
/// zero until a test moves it, and the camera looks at the world origin. The temporal resolve's acceptance scenes
/// render through it (TEMPORAL-RESOLVE, section 7).
/// </summary>
public sealed class TemporalFixture : IDisposable
{
    readonly GpuDeviceContext? _ownedGpu;
    readonly IGpuCommandList _commands;
    IGpuTexture _targetTexture;
    int _frame, _skippedPhases;

    /// <summary>320 x 180 with temporal rendering forced on, the shape an <c>IClassFixture</c> needs.</summary>
    public TemporalFixture() : this(320, 180, static s => s.ForceTemporalForTests = true) { }

    /// <summary>A fixture presenting at <paramref name="displayWidth"/> x <paramref name="displayHeight"/>.
    /// <paramref name="setup"/> runs once after the defaults. Temporal rendering stays off unless it asks.</summary>
    internal TemporalFixture(int displayWidth, int displayHeight, Action<Scene3D>? setup = null, RendererKind? renderer = null)
        : this(displayWidth, displayHeight, setup, null, renderer: renderer) { }

    // An injected device is borrowed. The caller keeps it alive until this fixture finishes disposing.
    internal TemporalFixture(int displayWidth, int displayHeight, Action<Scene3D>? setup, IGpuDevice? device,
        TemporalSubmittedPrograms? submittedPrograms = null, bool recordProgramSets = false, RendererKind? renderer = null,
        bool keepNativeUploads = false)
    {
        Device = device ?? (_ownedGpu = GpuDeviceContext.CreateHeadless()).GpuDevice;
        if (submittedPrograms is not null) Device = submittedPrograms.Record(Device, recordSets: recordProgramSets);
        IGpuResourceFactory f = Device.Factory;
        _targetTexture = CreateTarget(f, displayWidth, displayHeight);
        Target = f.CreateFramebuffer(null, _targetTexture);
        _commands = f.CreateCommandList();
        DisplayWidth = displayWidth;
        DisplayHeight = displayHeight;
        Scene = new Scene3D(Device, Target.Outputs, renderer: renderer, keepNativeUploads: keepNativeUploads || SkinnedFixturePreview.Traces);
        ApplyDefaults(Scene);
        setup?.Invoke(Scene);
    }

    internal static void ApplyDefaults(Scene3D scene)
    {
        scene.Post.UseSmoothPreset();
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.RenderOrigin = Vector3.Zero;
        scene.Camera.Target = Vector3.Zero;
        // Keep the fixture on Display unless the caller selects a mode.
        scene.Post.Temporal.HistoryDetail = TemporalHistoryDetail.Display;
    }

    public IGpuDevice Device { get; }

    public Scene3D Scene { get; }

    /// <summary>The display framebuffer every frame presents into.</summary>
    public IGpuFramebuffer Target { get; private set; }

    public int DisplayWidth { get; private set; }

    public int DisplayHeight { get; private set; }

    /// <summary>Records each frame's draws and copies through to the device's own list once set. Null by default.</summary>
    internal RecordingGpuCommandList? Recorder { get; private set; }

    internal RecordingGpuCommandList RecordSteps() => Recorder ??= new RecordingGpuCommandList(_commands) { Steps = [] };

    internal void StopRecordingSteps() => Recorder = null;

    /// <summary>Whether a frame nobody reads drains the device too. If not, its time is the submission alone.</summary>
    internal bool WaitsForUnreadFrames { get; set; } = true;

    /// <summary>Wall time of the last frame's Submit and drain, in milliseconds: the GPU work plus its submission.</summary>
    public double LastSubmitMilliseconds { get; private set; }

    /// <summary>One frame: Begin, a deterministic effect clock of n / 60 seconds, the draw callback with the frame
    /// number n (every Begin the fixture issued, skipped ones included, less the <see cref="SkipPhases"/> count),
    /// PrepareFrame, the recording into
    /// <see cref="Target"/>, Submit, a drain and the frame boundary, then the RGBA8 readback.</summary>
    public byte[] Frame(Action<Scene3D, int> draw)
    {
        Render(draw);
        byte[] picture = GpuReadback.ToRgba(Device, _targetTexture, DisplayWidth, DisplayHeight);
        // A lost device drops its work and still reads back, so only its diagnostics tell a failed frame.
        Assert.Null(Device.Diagnostics.DeviceLossReason);
        return picture;
    }

    /// <summary><see cref="Frame"/> without the readback, <paramref name="count"/> times.</summary>
    public void Frames(int count, Action<Scene3D, int> draw)
    {
        for (int i = 0; i < count; i++) Render(draw, wait: WaitsForUnreadFrames);
    }

    internal void ProfileFrame(Action<Scene3D, int> draw, GpuFrameSubmission submission,
        Action<IGpuCommandList> begin, Action<IGpuCommandList> end) => Render(draw, submission, begin, end);

    void Render(Action<Scene3D, int> draw, GpuFrameSubmission? submission = null,
        Action<IGpuCommandList>? begin = null, Action<IGpuCommandList>? end = null, bool wait = true)
    {
        MetalSuiteObservation.ObserveDeviceUse(_ownedGpu?.GpuDevice ?? Device);
        int n = _frame++ - _skippedPhases;
        Scene.Begin();
        Scene.EffectTimeSeconds = n / 60f;
        draw(Scene, n);
        Scene.PrepareFrame(DisplayWidth, DisplayHeight);
        if (Scene.SelectedRenderer != RendererKind.Native && Scene.TemporalResolveRendererForTests is null
            && (Scene.TemporalHistory.CaptureDetailPathForTests || TemporalDetailGateVariants.Selected != TemporalDetailGate.Production))
            Scene.InstallTemporalResolveForTests(TemporalDetailFixturePrograms.ForGate(TemporalDetailGate.Production));
        submission?.Begin();
        IGpuCommandList commands = (IGpuCommandList?)Recorder ?? _commands;
        Recorder?.Clear();
        Recorder?.Steps?.Clear();
        using (GpuRecording.Open(Device, commands, "TemporalFixture.Frame"))
        {
            begin?.Invoke(commands);
            Scene.RenderInternal(commands, DisplayWidth, DisplayHeight, Target);
            end?.Invoke(commands);
        }
        long submitted = Stopwatch.GetTimestamp();
        if (submission is null) Device.Submit(_commands);
        else submission.Submit(_commands);
        if (wait) Device.WaitForIdle();
        LastSubmitMilliseconds = Stopwatch.GetElapsedTime(submitted).TotalMilliseconds;
        // The frame boundary a game reaches every frame. A backend runs the destroys it deferred there (Vulkan
        // holds every disposed image and its memory until then), so a fixture that never reached it grew device
        // memory with every target the scene replaced.
        Device.Present();
    }

    /// <summary>A later render inside the frame the last <see cref="Frame"/> began, with no Begin, into a scratch
    /// target of <paramref name="width"/> x <paramref name="height"/>, as an offscreen capture makes. Returns its RGBA8
    /// pixels.</summary>
    public byte[] RenderSecond(int width, int height)
    {
        using IGpuTexture texture = CreateTarget(Device.Factory, width, height);
        using IGpuFramebuffer target = Device.Factory.CreateFramebuffer(null, texture);
        Scene.PrepareFrame(width, height);
        using (GpuRecording.Open(Device, _commands, "TemporalFixture.RenderSecond"))
            Scene.RenderInternal(_commands, width, height, target);
        Device.Submit(_commands);
        Device.WaitForIdle();
        return GpuReadback.ToRgba(Device, texture, width, height);
    }

    /// <summary>Begin <paramref name="count"/> frames without rendering them, so a fresh fixture can meet another at
    /// the same frame index and jitter phase.</summary>
    public void SkipFrames(int count)
    {
        for (int i = 0; i < count; i++) { Scene.Begin(); _frame++; }
    }

    /// <summary>Begin <paramref name="count"/> frames without rendering them and without counting them in the frame
    /// number the draw callback and the effect clock see, so a run starts its jitter sequence
    /// <paramref name="count"/> phases on and draws the same frames. Call it before the first frame.</summary>
    public void SkipPhases(int count)
    {
        SkipFrames(count);
        _skippedPhases += count;
    }

    /// <summary>The length of the preset's jitter sequence. A render size held down by the cap has a longer one.</summary>
    internal int JitterPeriod => TemporalJitter.PhaseCount(TemporalSettings.DisplayOverInternal(Scene.Post.Temporal.Upscale));

    /// <summary>Start again without history. Only for scenes without water, shadows and screen transitions, which outlive a cut.</summary>
    internal void Restart()
    {
        Assert.Equal(ShadowMode.Off, Scene.Post.Quality.Shadows.Mode);
        Scene.CameraCut();
        SkipFrames(TemporalJitter.Phase(-_frame, JitterPeriod));
        _skippedPhases = _frame;
    }

    /// <summary>Change the display size: drain, then rebuild <see cref="Target"/> at the same format.</summary>
    public void Resize(int displayWidth, int displayHeight)
    {
        Device.WaitForIdle();
        Target.Dispose();
        _targetTexture.Dispose();
        _targetTexture = CreateTarget(Device.Factory, displayWidth, displayHeight);
        Target = Device.Factory.CreateFramebuffer(null, _targetTexture);
        DisplayWidth = displayWidth;
        DisplayHeight = displayHeight;
    }

    static IGpuTexture CreateTarget(IGpuResourceFactory f, int width, int height) =>
        f.CreateTexture(GpuTextureDescription.Texture2D((uint)width, (uint)height, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));

    public void Dispose()
    {
        Scene.Dispose();
        _commands.Dispose();
        Target.Dispose();
        _targetTexture.Dispose();
        _ownedGpu?.Dispose();
    }
}
