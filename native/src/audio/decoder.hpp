#pragma once

#include "khaoz/khaoz_audio.h"

#include <memory>
#include <span>
#include <stop_token>
#include <utility>

namespace khaoz::audio {

class AudioSource;

struct ReadResult {
    uint32_t frames = 0;
    bool end = false;
    khaoz_audio_decode_reason_code reason = KHAOZ_AUDIO_DECODE_NONE;
};

class Decoder {
    std::stop_token cancellation_;

  protected:
    const std::stop_token& cancellation() const noexcept { return cancellation_; }

  public:
    virtual ~Decoder() = default;
    void set_cancellation(std::stop_token cancellation) noexcept { cancellation_ = std::move(cancellation); }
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
