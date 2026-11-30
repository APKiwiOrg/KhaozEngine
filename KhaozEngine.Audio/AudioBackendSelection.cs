using System;
using System.Runtime.InteropServices;
using KhaozEngine.Diagnostics;

namespace KhaozEngine.Audio;

internal static class AudioBackendSelection
{
    private static readonly string[] QualifiedNativeRids = ["osx-arm64"];
    private static readonly Lazy<bool> NativeProvider = new(
        () => Environment.GetEnvironmentVariable("KE_AUDIO_PROVIDER") switch
        {
            "native" => true,
            "openal" => false,
            _ => UsesNativeByDefault(RuntimeInformation.RuntimeIdentifier),
        });

    internal static bool UseNative => NativeProvider.Value;

    internal static bool UsesNativeByDefault(string runtimeIdentifier)
        => Array.IndexOf(QualifiedNativeRids, runtimeIdentifier) >= 0;

    internal static (IMusicBackend Music, ISfxBackend Sfx, IDisposable? Context) Open(ILogger logger)
    {
        if (UseNative)
        {
            NativeAudioContext? native = null;
            try
            {
                native = NativeAudioContext.Open(logger);
                return (new NativeMusicBackend(native, logger), new NativeSfxBackend(native, logger), native);
            }
            catch (NativeAudioException error) when (error.Reason == NativeAudioFailureReason.DeviceUnavailable)
            {
                logger.Warn("Audio unavailable. Using silent backends.", error);
                return (new NullMusicBackend(), new NullSfxBackend(), null);
            }
            catch
            {
                native?.Dispose();
                throw;
            }
        }

        OpenAlContext? openal = null;
        try
        {
            openal = new OpenAlContext(logger);
            return (new OpenAlMusicBackend(openal, logger), new OpenAlSfxBackend(openal, logger), openal);
        }
        catch (Exception error)
        {
            logger.Warn("Audio unavailable. Using silent backends.", error);
            openal?.Dispose();
            return (new NullMusicBackend(), new NullSfxBackend(), null);
        }
    }
}
