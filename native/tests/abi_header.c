#include "khaoz/khaoz_abi_version.h"
#include "khaoz/khaoz_native.h"

#include <stddef.h>

_Static_assert(sizeof(khaoz_status) == sizeof(int32_t), "status width");
_Static_assert(_Generic((khaoz_status)0, int32_t: 1, default: 0), "status type");
_Static_assert(_Generic(&khaoz_native_abi_version, uint32_t(KHAOZ_CALL*)(void): 1, default: 0), "version signature");
_Static_assert(_Generic(&khaoz_last_error_message, uint32_t(KHAOZ_CALL*)(char*, uint32_t): 1, default: 0),
               "error signature");

_Static_assert(sizeof(khaoz_audio_status) == 56, "audio status size");
_Static_assert(offsetof(khaoz_audio_status, frames_mixed) == 0, "audio status frames_mixed offset");
_Static_assert(offsetof(khaoz_audio_status, sink_frames) == 8, "audio status sink_frames offset");
_Static_assert(offsetof(khaoz_audio_status, sink_silence_frames) == 16, "audio status sink_silence_frames offset");
_Static_assert(offsetof(khaoz_audio_status, music_underrun_frames) == 24, "audio status music_underrun_frames offset");
_Static_assert(offsetof(khaoz_audio_status, music_state) == 32, "audio status music_state offset");
_Static_assert(offsetof(khaoz_audio_status, music_decode_reason) == 36, "audio status music_decode_reason offset");
_Static_assert(offsetof(khaoz_audio_status, active_one_shots) == 40, "audio status active_one_shots offset");
_Static_assert(offsetof(khaoz_audio_status, active_loops) == 44, "audio status active_loops offset");
_Static_assert(offsetof(khaoz_audio_status, device_available) == 48, "audio status device_available offset");
_Static_assert(offsetof(khaoz_audio_status, device_backend) == 52, "audio status device_backend offset");

int main(void) {
    char message = '?';
    return khaoz_native_abi_version() != KHAOZ_NATIVE_ABI_VERSION || khaoz_last_error_message(&message, 1u) != 0u ||
           message != '\0';
}
