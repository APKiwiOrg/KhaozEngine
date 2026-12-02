#include "khaoz/khaoz_audio.h"

#include "abi/abi_guard.hpp"
#include "audio_context.hpp"
#include "audio_tokens.hpp"
#include "mix_samples.hpp"

#include <mutex>
#include <unordered_map>

namespace {

using khaoz::audio::AudioContext;

class Contexts {
    std::mutex mutex_;
    std::unordered_map<uint64_t, std::shared_ptr<AudioContext>> entries_;

  public:
    void insert(khaoz_audio_context handle, std::shared_ptr<AudioContext> context) {
        const std::lock_guard lock(mutex_);
        entries_.emplace(handle.token, std::move(context));
    }

    std::shared_ptr<AudioContext> find(khaoz_audio_context handle) {
        const std::lock_guard lock(mutex_);
        const auto found = entries_.find(handle.token);
        return found == entries_.end() ? nullptr : found->second;
    }

    std::shared_ptr<AudioContext> remove(khaoz_audio_context handle) {
        const std::lock_guard lock(mutex_);
        auto node = entries_.extract(handle.token);
        return node.empty() ? nullptr : std::move(node.mapped());
    }
};

Contexts& contexts() {
    // A DLL static destructor may run under the Windows loader lock, where joining workers can deadlock.
    static auto* const instance = new Contexts();
    return *instance;
}

template <class T> bool valid_desc(const T* desc, uint32_t version = KHAOZ_AUDIO_MIXER_DESC_VERSION) noexcept {
    return desc != nullptr && desc->size >= sizeof(T) && desc->version == version;
}

bool valid_path(const char* path) noexcept { return path != nullptr && path[0] != '\0'; }

template <class Output, class F>
khaoz_status control(khaoz_audio_context context, Output* output, F&& invoke) noexcept {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (output == nullptr) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        *output = {};
        const auto active = contexts().find(context);
        return active ? invoke(*active, *output) : KHAOZ_ERROR_STALE_HANDLE;
    });
}

khaoz_status play(khaoz_audio_context context, const khaoz_audio_play_desc* desc, bool loop,
                  khaoz_audio_playback* playback) noexcept {
    return control(context, playback, [&](AudioContext& active, khaoz_audio_playback& result) -> khaoz_status {
        return valid_desc(desc) ? active.mixer.play(*desc, loop, result) : KHAOZ_ERROR_INVALID_ARGUMENT;
    });
}

} // namespace

khaoz_status khaoz::audio::register_context(std::shared_ptr<AudioContext> context, khaoz_audio_context& handle) {
    const auto token = next_mixer_token();
    if (token == 0) {
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    }
    contexts().insert({token}, std::move(context));
    handle = {token};
    return KHAOZ_OK;
}

khaoz_status KHAOZ_CALL khaoz_audio_create(const khaoz_audio_context_desc* desc, khaoz_audio_context* context) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (context == nullptr) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        *context = {};
        if (!valid_desc(desc)) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        return khaoz::audio::register_context(std::make_shared<AudioContext>(khaoz::audio::WorkerMode::threaded),
                                              *context);
    });
}

khaoz_status KHAOZ_CALL khaoz_audio_destroy(khaoz_audio_context context) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto removed = contexts().remove(context);
        if (!removed) {
            return KHAOZ_ERROR_STALE_HANDLE;
        }
        if (removed->output) {
            removed->output->close();
        }
        removed->mixer.close();
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_audio_music_start(khaoz_audio_context context, const khaoz_audio_music_desc* desc,
                                                khaoz_audio_asset_result* result) {
    return control(context, result, [&](AudioContext& active, khaoz_audio_asset_result& output) -> khaoz_status {
        if (!valid_desc(desc) || !valid_path(desc->path_utf8) || !khaoz::audio::valid_gain(desc->gain)) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        return active.mixer.music_start(desc->path_utf8, desc->gain, output);
    });
}

khaoz_status KHAOZ_CALL khaoz_audio_music_stop(khaoz_audio_context context) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto active = contexts().find(context);
        return active ? active->mixer.music_stop() : KHAOZ_ERROR_STALE_HANDLE;
    });
}

khaoz_status KHAOZ_CALL khaoz_audio_update(khaoz_audio_context context, const khaoz_audio_update_desc* desc,
                                           khaoz_audio_status* status) {
    return control(context, status, [&](AudioContext& active, khaoz_audio_status& output) -> khaoz_status {
        if (desc != nullptr && !valid_desc(desc)) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        const auto status = active.mixer.update(desc == nullptr ? khaoz_audio_update_desc{} : *desc, output);
        if (status == KHAOZ_OK && active.output) {
            active.output->report(output);
        }
        return status;
    });
}

khaoz_status KHAOZ_CALL khaoz_audio_query_output(khaoz_audio_context context, khaoz_audio_output_status* status) {
    return control(context, status, [](AudioContext& active, khaoz_audio_output_status& output) -> khaoz_status {
        if (active.output) {
            output = active.output->status();
        }
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_audio_clip_load(khaoz_audio_context context, const khaoz_audio_decoder_desc* desc,
                                              khaoz_audio_clip_result* result) {
    return control(context, result, [&](AudioContext& active, khaoz_audio_clip_result& output) -> khaoz_status {
        if (!valid_desc(desc, KHAOZ_AUDIO_DECODER_DESC_VERSION) || !valid_path(desc->path_utf8)) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        return active.mixer.clip_load(khaoz::audio::open_decoder(desc->path_utf8), output);
    });
}

khaoz_status KHAOZ_CALL khaoz_audio_clip_unload(khaoz_audio_context context, khaoz_audio_clip clip,
                                                khaoz_audio_reason* reason) {
    return control(context, reason, [&](AudioContext& active, khaoz_audio_reason& output) {
        return active.mixer.clip_unload(clip, output);
    });
}

khaoz_status KHAOZ_CALL khaoz_audio_one_shot(khaoz_audio_context context, const khaoz_audio_play_desc* desc,
                                             khaoz_audio_playback* playback) {
    return play(context, desc, false, playback);
}

khaoz_status KHAOZ_CALL khaoz_audio_one_shots_stop(khaoz_audio_context context) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto active = contexts().find(context);
        return active ? active->mixer.one_shots_stop() : KHAOZ_ERROR_STALE_HANDLE;
    });
}

khaoz_status KHAOZ_CALL khaoz_audio_loop_start(khaoz_audio_context context, const khaoz_audio_play_desc* desc,
                                               khaoz_audio_playback* playback) {
    return play(context, desc, true, playback);
}

khaoz_status KHAOZ_CALL khaoz_audio_loop_stop(khaoz_audio_context context, khaoz_audio_playback playback,
                                              khaoz_audio_reason* reason) {
    return control(context, reason, [&](AudioContext& active, khaoz_audio_reason& output) {
        return active.mixer.loop_stop(playback, output);
    });
}

khaoz_status KHAOZ_CALL khaoz_audio_voice_update(khaoz_audio_context context, khaoz_audio_playback playback,
                                                 const khaoz_audio_voice_desc* desc, khaoz_audio_reason* reason) {
    return control(context, reason, [&](AudioContext& active, khaoz_audio_reason& output) -> khaoz_status {
        return valid_desc(desc) ? active.mixer.voice_update(playback, *desc, output) : KHAOZ_ERROR_INVALID_ARGUMENT;
    });
}
