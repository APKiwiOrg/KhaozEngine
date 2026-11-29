#pragma once

#include "khaoz/khaoz_audio.h"

#include <cstdio>
#include <memory>

namespace khaoz::audio {

class AudioFile {
    struct Close {
        void operator()(std::FILE* file) const noexcept;
    };

    std::unique_ptr<std::FILE, Close> file_;
    bool fault_ = false;

  public:
    explicit AudioFile(const char* path);

    khaoz_audio_decode_reason open_reason = KHAOZ_AUDIO_DECODE_NONE;
    bool faulted() const noexcept { return fault_; }

    size_t read(void* destination, size_t size, size_t count = 1) noexcept;
    bool seek(int64_t offset, int origin) noexcept;
    int64_t tell() noexcept;
};

} // namespace khaoz::audio
