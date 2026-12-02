#pragma once

#include "decode_cancellation.hpp"
#include "khaoz/khaoz_audio.h"

#include <memory>
#include <span>
#include <utility>

namespace khaoz::audio {

class AudioSource;

struct ReadResult {
    uint32_t frames = 0;
    bool end = false;
    khaoz_audio_decode_reason_code reason = KHAOZ_AUDIO_DECODE_NONE;
};

class Decoder {
    std::shared_ptr<const DecodeCancellation> cancellation_;

  protected:
    const DecodeCancellation* cancellation() const noexcept { return cancellation_.get(); }

  public:
    virtual ~Decoder() = default;
    void set_cancellation(std::shared_ptr<const DecodeCancellation> cancellation) noexcept {
        cancellation_ = std::move(cancellation);
    }
    virtual uint32_t channels() const noexcept = 0;
    virtual uint32_t sample_rate() const noexcept = 0;
    virtual ReadResult read(std::span<int16_t> destination) = 0;
};

struct OpenResult {
    std::unique_ptr<Decoder> decoder;
    khaoz_audio_decode_reason_code reason = KHAOZ_AUDIO_DECODE_NONE;
};

OpenResult open_decoder(const char* path);
OpenResult open_decoder(const char* path, std::unique_ptr<AudioSource> source);

} // namespace khaoz::audio
