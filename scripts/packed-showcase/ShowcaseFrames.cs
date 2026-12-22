using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;
using static KhaozEngine.Gpu.Qualification.ShowcaseBundle;
using static KhaozEngine.Native.Interop.khaoz_gpu_presentation_flag;

namespace KhaozEngine.Gpu.Qualification;

internal sealed record MonitorBounds(int X, int Y, int Width, int Height);
internal sealed record DisplayRequest(string Action, string Mode, bool Vsync, int Width, int Height,
    MonitorBounds? Monitor = null);
internal sealed record DisplayObservation(string Mode, bool Maximized, bool Vsync, bool AppliedVsync,
    int X, int Y, string Border, string State, int Width, int Height, int LogicalWidth, int LogicalHeight,
    int FramebufferWidth, int FramebufferHeight, uint SwapchainWidth, uint SwapchainHeight,
    uint[] SupportedModes, uint PresentMode,
    ulong Generation, ulong AttemptsBefore, ulong AttemptsAfter = 0, int? DriverResult = null);
internal sealed record SceneImage(string File, int Width, int Height, string Sha256, string RgbaSha256, int SceneColors);
internal sealed record WorldCapture(DisplayRequest Request, DisplayObservation Observed, int WorldFrame, SceneImage Image);

internal sealed class ShowcaseFrames(AppWindow window, bool hosted) : IFrameCaptureTap
{
    static readonly Key[] DisplayKeys = [Key.F7, Key.F9, Key.F10];
    readonly CppGpuWindowDevice _device = (CppGpuWindowDevice)window.GpuDevice;
    readonly List<(DisplayRequest Request, DisplayObservation Observed, int WorldFrame, string Path)> _saved = [];
    MonitorBounds? _monitor;
    DisplayRequest? _request;
    DisplayObservation? _observed;
    bool _armed;
    bool _rendered;
    int _worldFrame;
    int _updates;

    internal bool MenuSeen { get; private set; }
    internal bool RoomEntered { get; private set; }
    internal int WorldFrames { get; private set; }

    internal void PlanBorderless()
    {
        // AppWindow targets the attached monitor, falling back to the primary when windowed.
        if (window.SilkWindow.Monitor is { } attached)
        {
            var bounds = attached.Bounds;
            _monitor = new(bounds.Origin.X, bounds.Origin.Y, bounds.Size.X, bounds.Size.Y);
        }
        else
        {
            var monitors = window.Monitors;
            Require(monitors.Count > 0, PlayerRefusal.DisplayTransition, "monitor");
            var primary = monitors[0];
            _monitor = new(primary.X, primary.Y, primary.Width, primary.Height);
        }
        Require(_monitor.Width > 0 && _monitor.Height > 0, PlayerRefusal.DisplayTransition, "monitor");
    }

    internal bool Update(InputState input, bool menu, bool world, int targetWidth, int targetHeight)
    {
        _rendered = false;
        MenuSeen |= menu;
        RoomEntered |= world;
        Require(!hosted || world, PlayerRefusal.MissingRoom, "3D");
        Require(!hosted || ++_updates <= 120, PlayerRefusal.MissingCapture, "frame limit");
        if (_observed is { DriverResult: null } captured)
        {
            var facts = _device.ReadPresentationObservation();
            Require(facts.present_attempts > captured.AttemptsBefore && facts.present_result is 0 or 1000001003,
                PlayerRefusal.MissingPresent, captured.Mode);
            _observed = captured with { AttemptsAfter = facts.present_attempts, DriverResult = facts.present_result };
        }
        if (world)
        {
            foreach (var key in DisplayKeys)
            {
                if (!input.WasPressed(key)) continue;
                Require(!_armed && _request is null, PlayerRefusal.MissingCapture, key.ToString());
                if (key == Key.F9 && window.WindowMode == WindowMode.BorderlessFullscreen)
                {
                    var bounds = _monitor ?? throw new PlayerException(PlayerRefusal.DisplayTransition, "monitor");
                    _request = Requested(key.ToString(), bounds.Width, bounds.Height) with { Monitor = bounds };
                    _monitor = null;
                }
                else
                {
                    _request = Requested(key.ToString(), key == Key.F10 ? targetWidth : window.WindowWidth,
                        key == Key.F10 ? targetHeight : window.WindowHeight);
                }
            }
        }
        return hosted && WorldFrames > 0 && !_armed && _saved.Count == 0;
    }

    internal void Rendered()
    {
        _rendered = true;
        ++WorldFrames;
    }

    DisplayRequest Requested(string action, int width, int height) =>
        new(action, window.WindowMode.ToString(), window.PresentMode == PresentMode.Vsync, width, height);

    internal void Track(bool pending, string? path, Exception? error)
    {
        if (error is not null) throw new PlayerException(PlayerRefusal.CaptureFailed, error.GetType().Name);
        if (pending && !_armed)
        {
            if (_request is null)
            {
                string action = _saved.Count switch
                {
                    0 => "world",
                    1 => "resize",
                    2 => "maximize",
                    3 => "restore",
                    _ => throw new PlayerException(PlayerRefusal.DisplayTransition, "F12"),
                };
                _request = Requested(action, window.WindowWidth, window.WindowHeight);
            }
            _armed = true;
            window.AddCaptureTap(this);
        }
        if (path is null) return;
        window.RemoveCaptureTap(this);
        _armed = false;
        if (_observed is not { DriverResult: not null } observed || _request is null)
            throw new PlayerException(PlayerRefusal.MissingPresent, path);
        _saved.Add((_request, observed, _worldFrame, path));
        _observed = null;
        _request = null;
        if (hosted) window.Close();
    }

    public unsafe void Record(FrameCaptureContext context)
    {
        if (_observed is not null || context.AcquireSwapchainImage() is not { } swapchain) return;
        Require(_rendered, PlayerRefusal.MissingRoom, "3D");
        _worldFrame = WorldFrames;
        var facts = _device.ReadPresentationObservation();
        ReadOnlySpan<uint> modes = facts.supported_modes;
        var surface = window.SilkWindow;
        var state = surface.WindowState;
        var border = surface.WindowBorder;
        bool maximized = state == Silk.NET.Windowing.WindowState.Maximized;
        string mode = state == Silk.NET.Windowing.WindowState.Fullscreen ? nameof(WindowMode.ExclusiveFullscreen)
            : border == Silk.NET.Windowing.WindowBorder.Hidden ? nameof(WindowMode.BorderlessFullscreen)
            : nameof(WindowMode.Windowed);
        var request = _request ?? throw new PlayerException(PlayerRefusal.MissingCapture, "F12");
        bool applied = (facts.legacy.flags & (uint)KHAOZ_GPU_PRESENTATION_VSYNC) != 0;
        _observed = new(mode, maximized, window.PresentMode == PresentMode.Vsync, applied,
            window.WindowX, window.WindowY, border.ToString(), state.ToString(),
            window.WindowWidth, window.WindowHeight, context.Frame.LogicalWidth, context.Frame.LogicalHeight,
            context.Frame.Width, context.Frame.Height, swapchain.Width, swapchain.Height,
            modes[..checked((int)facts.supported_mode_count)].ToArray(), facts.present_mode, facts.legacy.generation,
            facts.present_attempts);
        Require(mode == request.Mode && applied == request.Vsync && maximized == (request.Action == "maximize")
            && (request.Width, request.Height) == (_observed.Width, _observed.Height)
            && (_observed.Width, _observed.Height) == (context.Frame.Width, context.Frame.Height)
            && swapchain.Width == context.Frame.Width && swapchain.Height == context.Frame.Height,
            PlayerRefusal.DisplayTransition, request.Action);
        if (mode == nameof(WindowMode.BorderlessFullscreen))
            Require(state == Silk.NET.Windowing.WindowState.Normal
                && request.Monitor == new MonitorBounds(_observed.X, _observed.Y, _observed.Width, _observed.Height),
                PlayerRefusal.DisplayTransition, mode);
    }

    public void AfterSubmit(FrameCaptureContext context) { }
    public void Detach(Action<IDisposable> retire) { }

    internal List<WorldCapture> Finish()
    {
        Require(RoomEntered && WorldFrames > 0, PlayerRefusal.MissingRoom, "3D");
        Require(!_armed && _request is null && _saved.Count == (hosted ? 1 : 12),
            PlayerRefusal.MissingCapture, _saved.Count.ToString());
        var captures = new List<WorldCapture>();
        foreach (var (request, observed, frame, path) in _saved)
        {
            var image = Decode(path, observed.FramebufferWidth, observed.FramebufferHeight);
            captures.Add(new(request, observed, frame, image));
        }
        return captures;
    }

    static SceneImage Decode(string path, int width, int height)
    {
        byte[] bytes = File.ReadAllBytes(path);
        var image = ImageRgba.Decode(bytes);
        int longest = Math.Max(width, height);
        int Fit(int side) => longest <= 2560 ? side : (int)Math.Max(1, ((long)side * 2560 + longest / 2) / longest);
        Require((image.Width, image.Height) == (Fit(width), Fit(height)), PlayerRefusal.CaptureFailed, path);
        var colors = new HashSet<int>();
        for (int y = image.Height / 4; y < 3 * image.Height / 4; y += 4)
        for (int x = image.Width / 4; x < 3 * image.Width / 4; x += 4)
        {
            int i = (y * image.Width + x) * 4;
            colors.Add(image.Pixels[i] << 16 | image.Pixels[i + 1] << 8 | image.Pixels[i + 2]);
        }
        Require(colors.Count >= 16, PlayerRefusal.SceneContent, path);
        return new(Path.GetFileName(path), image.Width, image.Height, Convert.ToHexStringLower(SHA256.HashData(bytes)),
            Convert.ToHexStringLower(SHA256.HashData(image.Pixels)), colors.Count);
    }
}
