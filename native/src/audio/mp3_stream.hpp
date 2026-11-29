#pragma once

#include "audio_file.hpp"

#include <span>

namespace khaoz::audio {

bool is_vbri_frame(std::span<const uint8_t> frame, uint64_t stream_bytes) noexcept;
bool ends_on_mp3_frame(std::span<const uint8_t> bytes) noexcept;

class Mp3Stream {
    AudioSource& source_;
    int64_t start_ = 0;
    int64_t end_ = 0;
    int64_t cursor_ = 0;

  public:
    explicit Mp3Stream(AudioSource& source) : source_(source) {}

    bool initialize() noexcept;
    void trim_prefix(int64_t bytes) noexcept { start_ += bytes; }
    size_t read(void* destination, size_t bytes) noexcept;
    bool seek(int64_t offset, SeekOrigin origin) noexcept;
    int64_t tell() const noexcept { return cursor_ - start_; }
};

} // namespace khaoz::audio
