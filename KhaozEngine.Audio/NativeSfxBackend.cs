using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Diagnostics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_audio_update_flag;
using static KhaozEngine.Native.Interop.khaoz_audio_voice_flag;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Audio;

internal sealed unsafe class NativeSfxBackend(NativeAudioContext context, ILogger logger) : ISfxBackend, ISfxLoopBackend
{
    private readonly record struct Loop(int Buffer, ulong Token);

    private readonly List<ulong> _clips = new();
    private readonly Loop[] _loops = new Loop[KHAOZ_AUDIO_LOOP_CAPACITY];

    public string Name => context.Name;
    public int LoopCapacity => _loops.Length;

    public int Load(string path)
    {
        int free = _clips.IndexOf(0);
        if (free < 0) _clips.EnsureCapacity(_clips.Count + 1);
        using var lease = context.Borrow();
        fixed (byte* utf8 = NativeAudioContext.EncodePath(path))
        {
            var desc = new khaoz_audio_decoder_desc
            {
                size = (uint)sizeof(khaoz_audio_decoder_desc),
                version = KHAOZ_AUDIO_DECODER_DESC_VERSION,
                path_utf8 = (sbyte*)utf8,
            };
            khaoz_audio_clip_result result;
            var status = (khaoz_status_code)khaoz_audio_clip_load(lease.Token, &desc, &result);
            if (status != KHAOZ_OK) return -1;

            if (free >= 0)
            {
                _clips[free] = result.clip;
                return free;
            }
            _clips.Add(result.clip);
            return _clips.Count - 1;
        }
    }

    public void Unload(int handle) => TryUnloadSfx(handle);

    public bool TryUnloadSfx(int bufferHandle)
    {
        ulong token = Clip(bufferHandle);
        if (token == 0) return false;
        using var lease = context.Borrow();
        uint reason;
        var status = (khaoz_status_code)khaoz_audio_clip_unload(lease.Token, token, &reason);
        if (status != KHAOZ_OK)
        {
            logger.Warn($"Native audio could not unload an SFX buffer (status {status}, reason {reason}).");
            return false;
        }

        _clips[bufferHandle] = 0;
        for (int slot = 0; slot < _loops.Length; ++slot)
            if (_loops[slot].Buffer == bufferHandle) _loops[slot] = default;
        return true;
    }

    public void Play(int handle, float gain, float pitch, bool positional, Vector3 position)
        => Play(handle, gain, pitch, positional, position, SfxPriority.Normal);

    public void Play(int handle, float gain, float pitch, bool positional, Vector3 position, SfxPriority priority)
        => Play(handle, gain, pitch, positional, position, priority, SfxAttenuation.Default);

    public void Play(int handle, float gain, float pitch, bool positional, Vector3 position, SfxPriority priority,
        SfxAttenuation attenuation)
    {
        ulong clip = Clip(handle);
        if (clip == 0) return;
        var desc = PlayDescriptor(clip, gain, pitch, positional, position, priority, attenuation);
        using var lease = context.Borrow();
        ulong playback;
        var status = (khaoz_status_code)khaoz_audio_one_shot(lease.Token, &desc, &playback);
        if (status != KHAOZ_OK)
            logger.Warn($"Native audio could not play an SFX one-shot (status {status}).");
    }

    public void SetListener(Vector3 position, Vector3 forward, Vector3 up)
    {
        var desc = NativeAudioContext.UpdateDescriptor((uint)KHAOZ_AUDIO_UPDATE_LISTENER);
        desc.listener = new khaoz_audio_listener { position = Vec(position), forward = Vec(forward), up = Vec(up) };
        context.Update(&desc);
    }

    public SfxLoopBackendStartResult TryStartLoop(in SfxLoopPlayback playback)
    {
        ulong clip = Clip(playback.Buffer);
        if (clip == 0) return new(SfxLoopStartStatus.NotLoaded, default);

        var desc = PlayDescriptor(clip, playback.Gain, playback.Pitch, playback.Positional, playback.Position,
            SfxPriority.Normal, playback.Attenuation);
        using var lease = context.Borrow();
        ulong token;
        var status = (khaoz_status_code)khaoz_audio_loop_start(lease.Token, &desc, &token);
        if (status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY) return new(SfxLoopStartStatus.Capacity, default);
        if (status != KHAOZ_OK)
        {
            logger.Warn($"Native audio could not start an SFX loop (status {status}).");
            return new(SfxLoopStartStatus.BackendFailure, default);
        }

        int slot = Array.FindIndex(_loops, static loop => loop.Token == 0);
        _loops[slot] = new(playback.Buffer, token);
        return new(SfxLoopStartStatus.Started, new(slot, token));
    }

    public bool StopLoop(SfxLoopBackendHandle handle)
    {
        if (!Owns(handle)) return false;
        using var lease = context.Borrow();
        uint reason;
        var status = (khaoz_status_code)khaoz_audio_loop_stop(lease.Token, handle.Generation, &reason);
        if (status != KHAOZ_OK)
        {
            logger.Warn($"Native audio could not detach an SFX loop (status {status}, reason {reason}).");
            return false;
        }
        _loops[handle.Slot] = default;
        return true;
    }

    public bool SetLoopGain(SfxLoopBackendHandle handle, float gain)
        => UpdateLoop(handle, (uint)KHAOZ_AUDIO_VOICE_GAIN, gain, default);

    public bool SetLoopPosition(SfxLoopBackendHandle handle, Vector3 position)
        => UpdateLoop(handle, (uint)KHAOZ_AUDIO_VOICE_POSITION, 0f, position);

    public bool IsLoopActive(SfxLoopBackendHandle handle) => UpdateLoop(handle, 0, 0f, default);

    private bool UpdateLoop(SfxLoopBackendHandle handle, uint flags, float gain, Vector3 position)
    {
        if (!Owns(handle)) return false;
        var desc = new khaoz_audio_voice_desc
        {
            size = (uint)sizeof(khaoz_audio_voice_desc),
            version = KHAOZ_AUDIO_MIXER_DESC_VERSION,
            flags = flags,
            gain = gain,
            position = Vec(position),
        };
        using var lease = context.Borrow();
        uint reason;
        var status = (khaoz_status_code)khaoz_audio_voice_update(lease.Token, handle.Generation, &desc, &reason);
        if (status == KHAOZ_ERROR_STALE_HANDLE)
        {
            _loops[handle.Slot] = default;
            return false;
        }
        if (flags == 0) NativeAudioContext.Require((int)status, "query an SFX loop");
        return status == KHAOZ_OK;
    }

    public void StopAll()
    {
        using var lease = context.Borrow();
        NativeAudioContext.Require(khaoz_audio_one_shots_stop(lease.Token), "stop SFX one-shots");
        for (int slot = 0; slot < _loops.Length; ++slot)
            if (_loops[slot].Token != 0) StopLoop(new(slot, _loops[slot].Token));
    }

    public void Dispose()
    {
        _clips.Clear();
        Array.Clear(_loops);
    }

    private ulong Clip(int handle) => (uint)handle < (uint)_clips.Count ? _clips[handle] : 0;

    private bool Owns(SfxLoopBackendHandle handle)
        => (uint)handle.Slot < (uint)_loops.Length && handle.Generation != 0 && _loops[handle.Slot].Token == handle.Generation;

    private static khaoz_audio_vec3 Vec(Vector3 v) => new() { x = v.X, y = v.Y, z = v.Z };

    private static khaoz_audio_play_desc PlayDescriptor(ulong clip, float gain, float pitch, bool positional,
        Vector3 position, SfxPriority priority, SfxAttenuation attenuation) => new()
    {
        size = (uint)sizeof(khaoz_audio_play_desc),
        version = KHAOZ_AUDIO_MIXER_DESC_VERSION,
        clip = clip,
        gain = gain,
        pitch = pitch,
        positional = positional ? 1u : 0u,
        position = Vec(position),
        priority = (uint)priority,
        attenuation = new khaoz_audio_attenuation
        {
            reference_distance = attenuation.ReferenceDistance,
            rolloff_factor = attenuation.RolloffFactor,
            max_distance = attenuation.MaxDistance,
        },
    };
}
