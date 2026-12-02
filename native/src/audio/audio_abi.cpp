#include "khaoz/khaoz_audio.h"

#include "abi/abi_guard.hpp"
#include "decoder.hpp"

#include <cstddef>
#include <limits>
#include <mutex>
#include <unordered_map>

namespace {

using khaoz::audio::Decoder;

struct Stream {
    std::mutex mutex;
    std::unique_ptr<Decoder> decoder;
    khaoz_audio_decode_reason_code fault = KHAOZ_AUDIO_DECODE_NONE;
    bool end = false;
};

class DecoderHandles {
    std::mutex mutex_;
    std::unordered_map<khaoz_audio_decoder, std::shared_ptr<Stream>> streams_;
    khaoz_audio_decoder next_ = 1;

  public:
    khaoz_audio_decoder insert(std::shared_ptr<Stream> stream) {
        const std::lock_guard lock(mutex_);
        if (next_ == 0) {
            return 0;
        }
        const auto handle = next_++;
        streams_.emplace(handle, std::move(stream));
        return handle;
    }

    std::shared_ptr<Stream> find(khaoz_audio_decoder decoder) {
        const std::lock_guard lock(mutex_);
        const auto found = streams_.find(decoder);
        return found == streams_.end() ? nullptr : found->second;
    }

    std::shared_ptr<Stream> remove(khaoz_audio_decoder decoder) {
        const std::lock_guard lock(mutex_);
        auto node = streams_.extract(decoder);
        return node.empty() ? nullptr : std::move(node.mapped());
    }
};

DecoderHandles& handles() {
    static DecoderHandles instance;
    return instance;
}

khaoz_status decode_failure(khaoz_audio_decode_reason_code reason) noexcept {
    switch (reason) {
    case KHAOZ_AUDIO_DECODE_MISSING_FILE:
        khaoz::abi::set_last_error("The audio asset was not found.");
        return KHAOZ_ERROR_FAULTED;
    case KHAOZ_AUDIO_DECODE_UNSUPPORTED_FORMAT:
        khaoz::abi::set_last_error("The audio asset format is unsupported.");
        return KHAOZ_ERROR_UNSUPPORTED;
    case KHAOZ_AUDIO_DECODE_IO_FAULT:
        khaoz::abi::set_last_error("An I/O operation on the audio asset failed.");
        return KHAOZ_ERROR_FAULTED;
    default:
        khaoz::abi::set_last_error("The audio asset is malformed or truncated.");
        return KHAOZ_ERROR_FAULTED;
    }
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_audio_decoder_open(const khaoz_audio_decoder_desc* desc, khaoz_audio_decoder_info* info) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (info == nullptr) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        *info = {};
        if (desc == nullptr || desc->size < sizeof(*desc) || desc->version != KHAOZ_AUDIO_DECODER_DESC_VERSION ||
            desc->path_utf8 == nullptr || desc->path_utf8[0] == '\0') {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        auto opened = khaoz::audio::open_decoder(desc->path_utf8);
        if (!opened.decoder) {
            info->reason = static_cast<khaoz_audio_decode_reason>(opened.reason);
            return decode_failure(opened.reason);
        }

        const auto channels = opened.decoder->channels();
        const auto rate = opened.decoder->sample_rate();
        auto stream = std::make_shared<Stream>();
        stream->decoder = std::move(opened.decoder);
        const auto handle = handles().insert(std::move(stream));
        if (handle == 0) {
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        }
        *info = {handle, channels, rate, static_cast<khaoz_audio_decode_reason>(KHAOZ_AUDIO_DECODE_NONE)};
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_audio_decoder_read(khaoz_audio_decoder decoder, int16_t* destination,
                                                 uint32_t capacity_frames, khaoz_audio_decoder_read_result* result) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (result == nullptr) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        *result = {};
        if (destination == nullptr && capacity_frames != 0) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        const auto stream = handles().find(decoder);
        if (!stream) {
            return KHAOZ_ERROR_STALE_HANDLE;
        }

        const std::lock_guard lock(stream->mutex);
        if (stream->fault != KHAOZ_AUDIO_DECODE_NONE) {
            result->reason = static_cast<khaoz_audio_decode_reason>(stream->fault);
            return decode_failure(stream->fault);
        }
        if (stream->end) {
            result->end_of_stream = 1;
            return KHAOZ_OK;
        }
        if (!stream->decoder) {
            return KHAOZ_ERROR_STALE_HANDLE;
        }
        if (capacity_frames == 0) {
            return KHAOZ_OK;
        }
        const auto samples = static_cast<size_t>(capacity_frames) * stream->decoder->channels();
        if (samples > static_cast<size_t>(std::numeric_limits<std::ptrdiff_t>::max()) / sizeof(int16_t)) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        const auto read = stream->decoder->read(std::span(destination, samples));
        *result = {read.frames, read.end ? 1u : 0u, static_cast<khaoz_audio_decode_reason>(read.reason)};
        if (read.reason != KHAOZ_AUDIO_DECODE_NONE) {
            stream->fault = read.reason;
            stream->decoder.reset();
            return decode_failure(read.reason);
        }
        if (read.end) {
            stream->end = true;
            stream->decoder.reset();
        }
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_audio_decoder_close(khaoz_audio_decoder decoder) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto stream = handles().remove(decoder);
        if (!stream) {
            return KHAOZ_ERROR_STALE_HANDLE;
        }
        const std::lock_guard lock(stream->mutex);
        stream->decoder.reset();
        stream->fault = KHAOZ_AUDIO_DECODE_NONE;
        stream->end = false;
        return KHAOZ_OK;
    });
}
