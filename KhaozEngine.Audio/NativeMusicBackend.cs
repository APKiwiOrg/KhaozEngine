using System.Collections.Generic;
using KhaozEngine.Diagnostics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_audio_music_state_code;
using static KhaozEngine.Native.Interop.khaoz_audio_update_flag;

namespace KhaozEngine.Audio;

internal sealed unsafe class NativeMusicBackend(NativeAudioContext context, ILogger logger) : IMusicBackend
{
    private readonly List<string> _tracks = new();
    private bool _reportedFault;

    public string Name => context.Name;
    public int TrackCount => _tracks.Count;

    public bool IsPlaying => (khaoz_audio_music_state_code)context.Update(null).music_state is
        KHAOZ_AUDIO_MUSIC_PLAYING or KHAOZ_AUDIO_MUSIC_PAUSED or KHAOZ_AUDIO_MUSIC_UNDERRUN;

    public bool TryLoadTrack(string contentDirectory, string trackName)
    {
        if (MusicAssetPath.Find(contentDirectory, trackName) is { } path)
        {
            _tracks.Add(path);
            return true;
        }
        logger.Warn($"Native audio found no WAV, OGG or MP3 file for track '{trackName}' in '{contentDirectory}'.");
        return false;
    }

    public bool TryPlayTrack(int trackIndex, float volume)
    {
        if ((uint)trackIndex >= (uint)_tracks.Count) return false;
        string path = _tracks[trackIndex];
        _reportedFault = false;
        using var lease = context.Borrow();
        fixed (byte* utf8 = NativeAudioContext.EncodePath(path))
        {
            var desc = new khaoz_audio_music_desc
            {
                size = (uint)sizeof(khaoz_audio_music_desc),
                version = KHAOZ_AUDIO_MIXER_DESC_VERSION,
                path_utf8 = (sbyte*)utf8,
                gain = volume,
            };
            khaoz_audio_asset_result result;
            int status = khaoz_audio_music_start(lease.Token, &desc, &result);
            if (status == 0) return true;
            logger.Warn($"Native audio could not prime '{path}' (status {status}, reason {result.reason}, decoder {result.decode_reason}).");
            return false;
        }
    }

    public void SetVolume(float volume)
    {
        var desc = NativeAudioContext.UpdateDescriptor((uint)KHAOZ_AUDIO_UPDATE_MUSIC_GAIN);
        desc.music_gain = volume;
        context.Update(&desc);
    }

    public void Stop()
    {
        using var lease = context.Borrow();
        NativeAudioContext.Require(khaoz_audio_music_stop(lease.Token), "stop music");
    }

    public void Update()
    {
        var status = context.Update(null);
        if (!_reportedFault && (khaoz_audio_music_state_code)status.music_state == KHAOZ_AUDIO_MUSIC_FAULT)
        {
            _reportedFault = true;
            logger.Warn($"Native music decoding stopped with reason {status.music_decode_reason}.");
        }
    }

    public void Dispose() => _tracks.Clear();
}
