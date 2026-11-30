# Streaming audio fixtures

The mono and stereo fixtures are synthetic 0.28-second tones. The stereo file uses a
different frequency and phase on the right to expose channel swaps and
frame discontinuities. The MP3 encodes retain the generated Info frame
so parity covers encoder delay and padding. WAV fixtures are built in tests.

Run from this directory with FFmpeg 9.1 (libmp3lame) and oggenc from vorbis-tools 1.4.3.

```sh
fixture_work=$(mktemp -d)
for mode in mono stereo; do
    case "$mode" in
        mono)
            signal='0.24*sin(2*PI*431*t)*(1-t)'
            serial=4104
            ;;
        stereo)
            signal='0.24*sin(2*PI*431*t)*(1-t)|0.19*sin(2*PI*647*t+0.41)*(1-t)'
            serial=4105
            ;;
    esac
    ffmpeg -hide_banner -loglevel error -f lavfi -i "aevalsrc=${signal}:s=44100" -t 0.28 -c:a pcm_s16le -y "$fixture_work/$mode.wav"
    oggenc --quiet --serial "$serial" -q 3 -o "$mode.ogg" "$fixture_work/$mode.wav"
    ffmpeg -hide_banner -loglevel error -i "$fixture_work/$mode.wav" -map_metadata -1 -c:a libmp3lame -b:a 64k -y "$mode.mp3"
done
rm -r "$fixture_work"
```

`silence-tone-silence.mp3` is a 0.32-second stereo tone with silent first and last
frames. The MP3 has no seek header, leading ID3 tag or bit reservoir. The tests
replace ancillary bytes in its silent frames to verify that metadata-like bytes
preserve the complete decoded signal.

```sh
signal='if(between(t,0.06,0.18),0.24*sin(2*PI*431*t),0)|if(between(t,0.06,0.18),0.19*sin(2*PI*647*t),0)'
ffmpeg -hide_banner -loglevel error -f lavfi -i "aevalsrc='${signal}':s=44100" -t 0.32 \
    -c:a libmp3lame -b:a 64k -reservoir 0 -write_xing 0 -id3v2_version 0 -y silence-tone-silence.mp3
```

`mp3-framing-48k.mp3` contains eleven 960-byte stereo frames at 48 kHz.
Its silent regions hold the synthetic sync run used to test that the
decoder follows whole frames through to the final audio boundary.

```sh
fixture_work=$(mktemp -d)
signal='if(between(t,0.10,0.18),0.24*sin(2*PI*431*t),0)|if(between(t,0.10,0.18),0.19*sin(2*PI*647*t),0)'
ffmpeg -hide_banner -loglevel error -f lavfi -i "aevalsrc='${signal}':s=48000" -t 0.3 \
    -c:a libmp3lame -b:a 320k -reservoir 0 -write_xing 0 -id3v2_version 0 -y "$fixture_work/high-input.mp3"
dd if="$fixture_work/high-input.mp3" of=mp3-framing-48k.mp3 bs=960 count=11
rm -r "$fixture_work"
```

The native mixer's mono SFX fixture uses stereo output samples captured from the engine's
OpenAL Soft 1.23.1 package. The capture uses `ALC_SOFT_loopback` with a float stereo output
at 48 kHz and the default speaker renderer. A looping mono PCM16 source holds sample 8192.
The listener faces negative Z with positive Y up. The distance model is inverse-distance
clamped, with reference 2, rolloff 0.5 and maximum distance 6. Each row uses a new source and
takes the last stereo frame after rendering 512 frames so the initial gain ramp has settled.
The native test checks both channels with a tolerance of one millionth for float rounding.

The speaker captures include elevations of 89.9 and 89.99 degrees to cover the incumbent's
rounded vertical projection. The threaded teardown case feeds one synthetic silent 192-byte
MPEG-2 Layer III frame at 24 kHz followed by a damaged suffix. Its 576 source frames let the
real decode worker reach the held read without a sink draining the output ring.
