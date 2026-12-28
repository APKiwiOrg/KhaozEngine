using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal.Animation;

/// <summary>Why the native evaluator refused a call. The public types cannot reach these.</summary>
internal enum AnimationRefusal
{
    DescriptorSize = khaoz_animation_reason.KHAOZ_ANIMATION_REASON_DESCRIPTOR_SIZE,
    DescriptorVersion = khaoz_animation_reason.KHAOZ_ANIMATION_REASON_DESCRIPTOR_VERSION,
    Argument = khaoz_animation_reason.KHAOZ_ANIMATION_REASON_ARGUMENT,
    Slice = khaoz_animation_reason.KHAOZ_ANIMATION_REASON_SLICE,
    Range = khaoz_animation_reason.KHAOZ_ANIMATION_REASON_RANGE,
    Topology = khaoz_animation_reason.KHAOZ_ANIMATION_REASON_TOPOLOGY,
    StaleToken = khaoz_animation_reason.KHAOZ_ANIMATION_REASON_STALE_TOKEN,
    WrongKind = khaoz_animation_reason.KHAOZ_ANIMATION_REASON_WRONG_KIND,
    StaleRevision = khaoz_animation_reason.KHAOZ_ANIMATION_REASON_STALE_REVISION,
    Busy = khaoz_animation_reason.KHAOZ_ANIMATION_REASON_BUSY,
    DuplicateAnimator = khaoz_animation_reason.KHAOZ_ANIMATION_REASON_DUPLICATE_ANIMATOR,
    Capacity = khaoz_animation_reason.KHAOZ_ANIMATION_REASON_CAPACITY,
    HostAllocation = khaoz_animation_reason.KHAOZ_ANIMATION_REASON_HOST_ALLOCATION,
}

/// <summary>What a native refusal names.</summary>
internal readonly record struct AnimationRefusalDetails(
    AnimationRefusal Reason, khaoz_animation_field Field, uint Step, uint Row, uint Element, ulong Token,
    ulong Expected, ulong Actual, int NativeStatus);

internal sealed class AnimationStateException(AnimationRefusalDetails details, string message)
    : InvalidOperationException(message)
{
    internal AnimationRefusalDetails Details { get; } = details;
}

internal sealed class AnimationAllocationException(AnimationRefusalDetails details, string message)
    : OutOfMemoryException(message)
{
    internal AnimationRefusalDetails Details { get; } = details;
}

internal static class AnimationCall
{
    internal static unsafe void ThrowIfFailed(int status, in khaoz_animation_refusal refusal)
    {
        if (status == (int)khaoz_status_code.KHAOZ_OK) return;

        var details = new AnimationRefusalDetails((AnimationRefusal)refusal.reason, (khaoz_animation_field)refusal.field,
            refusal.step, refusal.row, refusal.element, refusal.token, refusal.expected, refusal.actual, status);
        sbyte* text = stackalloc sbyte[256];
        KhaozNative.khaoz_last_error_message(text, 256);
        string message = $"The native animation code refused the call ({details.Reason}, {details.Field}): {new string(text)}";
        throw status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY
            ? new AnimationAllocationException(details, message)
            : new AnimationStateException(details, message);
    }
}
