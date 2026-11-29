using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_audio_decode_reason_code;

namespace KhaozEngine.Audio.Decoding;

internal sealed class NativePcmDecoder : IPcmDecoder
{
    private readonly DecoderHandle _handle = new();
    private short[]? _pendingFrame;
    private int _pendingOffset;

    public int Channels { get; }
    public int SampleRate { get; }

    private unsafe NativePcmDecoder(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (path.Contains('\0'))
            throw new ArgumentException("An audio path cannot contain NUL.", nameof(path));

        byte[] utf8 = Encoding.UTF8.GetBytes(path + '\0');
        fixed (byte* borrowedPath = utf8)
        {
            var desc = new khaoz_audio_decoder_desc
            {
                size = (uint)sizeof(khaoz_audio_decoder_desc),
                version = KhaozNative.KHAOZ_AUDIO_DECODER_DESC_VERSION,
                path_utf8 = (sbyte*)borrowedPath
            };
            khaoz_audio_decoder_info info;
            int status = KhaozNative.khaoz_audio_decoder_open(&desc, &info);
            if (status != 0)
                throw DecodeFailure(status, info.reason, path);

            _handle.TakeOwnership(info.decoder);
            Channels = checked((int)info.channels);
            SampleRate = checked((int)info.sample_rate);
            _pendingOffset = Channels;
        }
    }

    internal static IPcmDecoder Open(string path) => new NativePcmDecoder(path);

    public int ReadSamples(short[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        Span<short> destination = buffer.AsSpan(offset, count);
        bool acquired = false;
        try
        {
            _handle.DangerousAddRef(ref acquired);
            ulong token = unchecked((ulong)_handle.DangerousGetHandle());
            int copied = CopyPending(destination);
            Span<short> rest = destination[copied..];
            int aligned = rest.Length / Channels * Channels;
            int read = aligned == 0 ? 0 : ReadFrames(token, rest[..aligned]);
            if (read == aligned && read < rest.Length)
            {
                _pendingFrame ??= new short[Channels];
                if (ReadFrames(token, _pendingFrame) != 0)
                {
                    _pendingOffset = 0;
                    read += CopyPending(rest[read..]);
                }
            }
            return copied + read;
        }
        finally
        {
            if (acquired)
                _handle.DangerousRelease();
        }
    }

    private int CopyPending(Span<short> destination)
    {
        int count = Math.Min(destination.Length, Channels - _pendingOffset);
        if (count != 0)
        {
            _pendingFrame.AsSpan(_pendingOffset, count).CopyTo(destination);
            _pendingOffset += count;
        }
        return count;
    }

    private unsafe int ReadFrames(ulong token, Span<short> destination)
    {
        fixed (short* pcm = destination)
        {
            khaoz_audio_decoder_read_result result;
            int status = KhaozNative.khaoz_audio_decoder_read(token, pcm, (uint)(destination.Length / Channels), &result);
            if (status != 0)
                throw DecodeFailure(status, result.reason, null);
            return checked((int)result.frames_written * Channels);
        }
    }

    private static Exception DecodeFailure(int status, uint reason, string? path) =>
        (khaoz_audio_decode_reason_code)reason switch
        {
            KHAOZ_AUDIO_DECODE_MISSING_FILE => new FileNotFoundException("The audio asset was not found.", path),
            KHAOZ_AUDIO_DECODE_UNSUPPORTED_FORMAT => new NotSupportedException("The audio asset format is unsupported."),
            KHAOZ_AUDIO_DECODE_MALFORMED_DATA => new InvalidDataException("The audio asset is malformed or truncated."),
            KHAOZ_AUDIO_DECODE_IO_FAULT => new IOException("An I/O operation on the audio asset failed."),
            _ when status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY => new OutOfMemoryException(),
            _ => new IOException($"The native audio decoder returned status {status}.")
        };

    public void Dispose() => _handle.Dispose();

    private sealed class DecoderHandle() : SafeHandle(IntPtr.Zero, ownsHandle: true)
    {
        public override bool IsInvalid => handle == IntPtr.Zero;

        public void TakeOwnership(ulong token) => SetHandle(unchecked((nint)token));

        protected override bool ReleaseHandle() =>
            KhaozNative.khaoz_audio_decoder_close(unchecked((ulong)handle)) == 0;
    }
}
