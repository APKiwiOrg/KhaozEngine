using System.Threading;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal.Animation;

/// <summary>A bone mask's native copy. A mask never changes.</summary>
internal sealed unsafe class NativeMaskUpload
{
    readonly NativeAnimationToken _token = new();

    internal ulong Token => _token.Value;
    internal long Stamp { get; private set; }

    internal static NativeMaskUpload Of(BoneMask mask)
    {
        if (mask.NativeUpload is { } uploaded) return uploaded;

        var upload = new NativeMaskUpload();
        fixed (float* weights = mask.Weights)
        {
            var desc = new khaoz_animation_mask_desc
            {
                size = (uint)sizeof(khaoz_animation_mask_desc),
                version = KhaozNative.KHAOZ_ANIMATION_DESCRIPTOR_VERSION,
                weights = weights,
                count = (uint)mask.NodeCount,
            };
            khaoz_animation_refusal refusal;
            ulong token;
            int status = KhaozNative.khaoz_animation_mask_create(&desc, &token, &refusal);
            AnimationCall.ThrowIfFailed(status, refusal);
            upload._token.Own(token);
        }

        upload.Stamp = NativeAnimationToken.NextStamp();
        return Interlocked.CompareExchange(ref mask.NativeUpload, upload, null) ?? upload;
    }
}
