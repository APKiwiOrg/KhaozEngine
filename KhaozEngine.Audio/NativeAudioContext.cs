using System;
using System.Runtime.InteropServices;
using System.Text;
using KhaozEngine.Diagnostics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_audio_device_backend_code;

namespace KhaozEngine.Audio;

internal sealed unsafe class NativeAudioContext : SafeHandle
{
    private readonly ILogger _logger;
    private khaoz_audio_device_backend_code _backend;
    private ulong _outputGeneration;

    private NativeAudioContext(ILogger logger) : base(0, ownsHandle: true) => _logger = logger;

    public override bool IsInvalid => handle == 0;

    internal string Name => _backend switch
    {
        KHAOZ_AUDIO_DEVICE_WASAPI => "Native audio (WASAPI)",
        KHAOZ_AUDIO_DEVICE_CORE_AUDIO => "Native audio (Core Audio)",
        KHAOZ_AUDIO_DEVICE_PULSE_AUDIO => "Native audio (PulseAudio)",
        KHAOZ_AUDIO_DEVICE_ALSA => "Native audio (ALSA)",
        _ => "Native audio (no output)",
    };

    internal static NativeAudioContext Open(ILogger logger)
    {
        NativeProbeResult runtime = NativeLibraryGate.Probe();
        if (runtime.Status != NativeProbeStatus.Ready)
            throw Refuse(runtime, runtime.Status switch
            {
                NativeProbeStatus.UnsupportedRid => NativeAudioFailureReason.UnsupportedRuntime,
                NativeProbeStatus.MissingExport => NativeAudioFailureReason.MissingExport,
                NativeProbeStatus.AbiMismatch => NativeAudioFailureReason.AbiMismatch,
                _ => NativeAudioFailureReason.RuntimeLoadFailed,
            }, $"The native runtime probe returned {runtime.Status}.");

        var owner = new NativeAudioContext(logger);
        try
        {
            var desc = new khaoz_audio_context_desc
            {
                size = (uint)sizeof(khaoz_audio_context_desc),
                version = KHAOZ_AUDIO_MIXER_DESC_VERSION,
            };
            khaoz_audio_context token;
            int created = khaoz_audio_create_default(&desc, &token);
            if (created != 0)
                throw Refuse(runtime, NativeAudioFailureReason.ContextCreationFailed,
                    $"Creating the native mixer returned status {created}.");
            owner.SetHandle(unchecked((nint)token.token));

            var status = owner.QueryOutput();
            if ((khaoz_audio_device_backend_code)status.backend is KHAOZ_AUDIO_DEVICE_UNAVAILABLE or KHAOZ_AUDIO_DEVICE_DISABLED)
                throw Refuse(runtime, NativeAudioFailureReason.DeviceUnavailable, "No default playback device is available.");

            owner.RecordOutput(status);
            return owner;
        }
        catch (EntryPointNotFoundException error)
        {
            owner.Dispose();
            throw Refuse(runtime, NativeAudioFailureReason.MissingExport, "The native audio exports are unavailable.", error);
        }
        catch
        {
            owner.Dispose();
            throw;
        }
    }

    private static NativeAudioException Refuse(NativeProbeResult runtime, NativeAudioFailureReason reason,
        string detail, Exception? inner = null)
        => new(reason, runtime.RuntimeIdentifier, runtime.ExpectedAbi, runtime.ActualAbi, detail, inner);

    internal void PollOutput() => RecordOutput(QueryOutput());

    private khaoz_audio_output_status QueryOutput()
    {
        using var lease = Borrow();
        khaoz_audio_output_status output;
        Require(khaoz_audio_query_output(lease.Token, &output), "query the audio output");
        return output;
    }

    private void RecordOutput(khaoz_audio_output_status status)
    {
        var backend = (khaoz_audio_device_backend_code)status.backend;
        if (backend == _backend && status.generation == _outputGeneration) return;
        _backend = backend;
        _outputGeneration = status.generation;
        if (backend == KHAOZ_AUDIO_DEVICE_UNAVAILABLE)
            _logger.Warn("Native audio lost its default output. Playback state is retained.");
        else
            _logger.Info($"Audio output is now {Name}.");
    }

    internal khaoz_audio_status Update(khaoz_audio_update_desc* desc)
    {
        using var lease = Borrow();
        khaoz_audio_status status;
        Require(khaoz_audio_update(lease.Token, desc, &status), "update the mixer");
        return status;
    }

    internal static khaoz_audio_update_desc UpdateDescriptor(uint flags) => new()
    {
        size = (uint)sizeof(khaoz_audio_update_desc),
        version = KHAOZ_AUDIO_MIXER_DESC_VERSION,
        flags = flags,
    };

    internal static byte[] EncodePath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (path.Contains('\0'))
            throw new ArgumentException("An audio path cannot contain NUL.", nameof(path));
        return Encoding.UTF8.GetBytes(path + '\0');
    }

    internal static void Require(int status, string operation)
    {
        if (status != 0)
            throw new InvalidOperationException($"Could not {operation}. Native audio returned status {status}.");
    }

    internal Lease Borrow() => new(this);

    protected override bool ReleaseHandle() => khaoz_audio_destroy(new khaoz_audio_context
    {
        token = unchecked((ulong)handle),
    }) == 0;

    internal readonly ref struct Lease
    {
        private readonly NativeAudioContext _owner;
        internal khaoz_audio_context Token => new() { token = unchecked((ulong)_owner.DangerousGetHandle()) };

        internal Lease(NativeAudioContext owner)
        {
            bool acquired = false;
            owner.DangerousAddRef(ref acquired);
            _owner = owner;
        }

        public void Dispose() => _owner.DangerousRelease();
    }
}
