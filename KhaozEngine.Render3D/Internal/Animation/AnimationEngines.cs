using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal.Animation;

internal static class AnimationEngines
{
    static readonly string[] Exports =
    [
        nameof(KhaozNative.khaoz_animation_skeleton_create),
        nameof(KhaozNative.khaoz_animation_skeleton_replace),
        nameof(KhaozNative.khaoz_animation_clip_create),
        nameof(KhaozNative.khaoz_animation_clip_replace),
        nameof(KhaozNative.khaoz_animation_mask_create),
        nameof(KhaozNative.khaoz_animation_animator_create),
        nameof(KhaozNative.khaoz_animation_release),
        nameof(KhaozNative.khaoz_animation_sample),
        nameof(KhaozNative.khaoz_animation_step_batch),
    ];

    static readonly Lazy<AnimationEngine> Probed = new(Probe);

    // C# poses are the faster ones today, so native code is chosen only by the override.
    static readonly bool NativeByDefault = false;

    /// <summary>The engine a test host asks for, set before it constructs anything.</summary>
    internal static AnimationEngine? Override { get; set; }

    /// <summary>The engine a new player or stack gets.</summary>
    internal static AnimationEngine Current => Override ?? (NativeByDefault ? Probed.Value : AnimationEngine.Managed);

    static AnimationEngine Probe()
    {
        NativeProbeResult result = NativeLibraryGate.Probe();
        if (result.Status is NativeProbeStatus.UnsupportedRid or NativeProbeStatus.LoadFailed)
            return AnimationEngine.Managed;

        nint library = NativeLibraryGate.Require();
        int present = 0;
        foreach (string export in Exports)
            if (NativeLibrary.TryGetExport(library, export, out _)) present++;
        if (present == 0) return AnimationEngine.Managed;
        return present == Exports.Length
            ? AnimationEngine.Native
            : throw new NativeLibraryUnavailableException(result with { Status = NativeProbeStatus.MissingExport });
    }
}
