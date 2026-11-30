#pragma once

#include "khaoz/khaoz_audio.h"

#include <cstdio>
#include <memory>

namespace khaoz::audio {

enum class SeekOrigin : uint8_t { begin = SEEK_SET, current = SEEK_CUR, end = SEEK_END };

class AudioSource {
  public:
    virtual ~AudioSource() = default;
    virtual bool faulted() const noexcept = 0;
    virtual size_t read(void* destination, size_t size, size_t count = 1) noexcept = 0;
    virtual bool seek(int64_t offset, SeekOrigin origin) noexcept = 0;
    virtual int64_t tell() noexcept = 0;
};

class AudioFile final : public AudioSource {
    struct Close {
        void operator()(std::FILE* file) const noexcept;
    };

    std::unique_ptr<std::FILE, Close> file_;
    bool fault_ = false;

  public:
    explicit AudioFile(const char* path);

    khaoz_audio_decode_reason_code open_reason = KHAOZ_AUDIO_DECODE_NONE;
    std::FILE* stream() const noexcept { return file_.get(); }
    bool faulted() const noexcept override { return fault_; }

    size_t read(void* destination, size_t size, size_t count = 1) noexcept override;
    bool seek(int64_t offset, SeekOrigin origin) noexcept override;
    int64_t tell() noexcept override;
};

} // namespace khaoz::audio
