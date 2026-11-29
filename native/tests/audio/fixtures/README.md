# Streaming audio fixtures

The four files are synthetic 0.28-second tones. The stereo file uses a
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
