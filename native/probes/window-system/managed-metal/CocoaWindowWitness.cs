using System;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace KhaozEngine.Probes.MetalWindow;

[StructLayout(LayoutKind.Sequential)]
readonly record struct CocoaPresentationState(ulong OcclusionState, double SampledAt, uint Sampled, uint OcclusionVisible,
    uint HasScreen, uint DisplayId, uint AppActive, uint KeyWindow, uint WindowVisible)
{
    internal bool CanObservePresentation => Sampled != 0 && OcclusionVisible != 0 && HasScreen != 0;
}

[StructLayout(LayoutKind.Sequential)]
readonly record struct CocoaLayerConfiguration(ulong MaximumDrawableCount, ulong PixelFormat, double RefreshRateHz,
    uint DisplayId, uint DisplaySyncEnabled, uint FramebufferOnly, uint PresentsWithTransaction, uint Opaque);

[StructLayout(LayoutKind.Sequential)]
readonly record struct CocoaWindowState(double PointWidth, double PointHeight, double Scale,
    double LayerWidth, double LayerHeight, uint ViewLive, uint LayerAttached, uint Visible, uint CloseStarted)
{
    internal bool HasLiveAttachment => ViewLive != 0 && LayerAttached != 0 && CloseStarted == 0;
}

[StructLayout(LayoutKind.Sequential)]
readonly record struct CocoaControlDrain(CocoaWindowState Before, CocoaWindowState After, ulong Serial, ulong Drawable,
    uint Outstanding, uint QueueCompleted, CocoaDrawableState AtDrainEnd)
{
    internal bool KeptHostThroughRetirement(CocoaDrawableState held) => Serial == held.Serial && Drawable == held.Drawable &&
        Outstanding != 0 && QueueCompleted != 0 && Before.HasLiveAttachment && After.HasLiveAttachment &&
        AtDrainEnd.Serial == held.Serial && AtDrainEnd.Drawable == held.Drawable && AtDrainEnd.Retired;
}

[StructLayout(LayoutKind.Sequential)]
readonly record struct CocoaDrawableState(ulong Serial, ulong Drawable, ulong ReportedDrawable, ulong Width, ulong Height,
    [property: JsonNumberHandling(JsonNumberHandling.AllowNamedFloatingPointLiterals)] double PresentedTime,
    uint Called, uint Held, uint Completed, uint DrainReleased, uint Alive,
    CocoaPresentationState AtAcquire = default, CocoaPresentationState AtPresent = default, CocoaPresentationState AtHandler = default,
    double HandlerObservedAt = 0, uint HandlerOnMainThread = 0)
{
    internal bool MatchesPresentation => Called != 0 && ReportedDrawable == Drawable;
    internal bool Retired => Completed != 0 && (MatchesPresentation || Alive == 0);
}

sealed partial class CocoaWindowWitness : IDisposable
{
    readonly nint _handle;

    internal CocoaWindowWitness(nint window)
    {
        _handle = Watch(window);
        if (_handle == 0) throw new InvalidOperationException("Could not observe the stock Cocoa CAMetalLayer.");
    }

    internal CocoaWindowState Window { get { ReadWindow(_handle, out var state); return state; } }
    internal CocoaPresentationState Presentation { get { ReadWindowPresentation(_handle, out var state); return state; } }
    internal CocoaLayerConfiguration LayerConfiguration { get { ReadLayerConfiguration(_handle, out var state); return state; } }
    internal CocoaDrawableState Drawable { get { ReadDrawable(_handle, out var state); return state; } }
    internal CocoaControlDrain ControlDrain { get { ReadControlDrain(_handle, out var state); return state; } }
    internal ulong RegistryId => DeviceId(_handle);
    internal string? DeviceClass => Marshal.PtrToStringUTF8(DeviceClassName(_handle));
    internal void ClearDrawable() => ClearDrawable(_handle);
    internal bool HoldDrawable(bool control) => HoldDrawable(_handle, control);
    internal void ReleaseDrawable() => ReleaseDrawable(_handle);
    internal bool MoveToScale(bool retina) => MoveToScale(_handle, retina);
    public void Dispose() => Unwatch(_handle);

    const string Library = "cocoa_window_witness";

    [LibraryImport(Library, EntryPoint = "smoke_watch_window")]
    private static partial nint Watch(nint window);

    [LibraryImport(Library, EntryPoint = "smoke_unwatch_window")]
    private static partial void Unwatch(nint handle);

    [LibraryImport(Library, EntryPoint = "smoke_read_window")]
    private static partial void ReadWindow(nint handle, out CocoaWindowState state);

    [LibraryImport(Library, EntryPoint = "smoke_read_window_presentation")]
    private static partial void ReadWindowPresentation(nint handle, out CocoaPresentationState state);

    [LibraryImport(Library, EntryPoint = "smoke_read_layer_configuration")]
    private static partial void ReadLayerConfiguration(nint handle, out CocoaLayerConfiguration state);

    [LibraryImport(Library, EntryPoint = "smoke_read_drawable")]
    private static partial void ReadDrawable(nint handle, out CocoaDrawableState state);

    [LibraryImport(Library, EntryPoint = "smoke_read_control_drain")]
    private static partial void ReadControlDrain(nint handle, out CocoaControlDrain state);

    [LibraryImport(Library, EntryPoint = "smoke_device_id")]
    private static partial ulong DeviceId(nint handle);

    [LibraryImport(Library, EntryPoint = "smoke_device_class")]
    private static partial nint DeviceClassName(nint handle);

    [LibraryImport(Library, EntryPoint = "smoke_clear_drawable")]
    private static partial void ClearDrawable(nint handle);

    [LibraryImport(Library, EntryPoint = "smoke_hold_drawable")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool HoldDrawable(nint handle, [MarshalAs(UnmanagedType.I1)] bool control);

    [LibraryImport(Library, EntryPoint = "smoke_release_drawable")]
    private static partial void ReleaseDrawable(nint handle);

    [LibraryImport(Library, EntryPoint = "smoke_move_to_scale")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool MoveToScale(nint handle, [MarshalAs(UnmanagedType.I1)] bool retina);

    [LibraryImport(Library, EntryPoint = "smoke_pump")]
    internal static partial void Pump();
}
