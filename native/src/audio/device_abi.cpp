#include "audio_context.hpp"

#include "abi/abi_guard.hpp"

khaoz_status KHAOZ_CALL khaoz_audio_create_default(const khaoz_audio_context_desc* desc, khaoz_audio_context* context) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (context == nullptr) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        *context = {};
        if (desc == nullptr || desc->size < sizeof(*desc) || desc->version != KHAOZ_AUDIO_MIXER_DESC_VERSION) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        return khaoz::audio::register_context(khaoz::audio::make_default_audio_context(), *context);
    });
}
