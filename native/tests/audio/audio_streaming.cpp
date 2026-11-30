#include <doctest/doctest.h>

#include "audio/audio_file.hpp"
#include "audio/decoder.hpp"

#include <algorithm>
#include <array>
#include <cstring>
#include <string_view>

namespace {

using khaoz::audio::SeekOrigin;

class LongWaveSource final : public khaoz::audio::AudioSource {
    static constexpr uint32_t pcm_bytes = 4 * 1024 * 1024;
    static constexpr int64_t header_bytes = 44;
    static constexpr std::string_view prefix{"RIFF\x24\0\x40\0WAVE"
                                             "fmt \x10\0\0\0\x01\0\x01\0\x40\x1f\0\0\x80\x3e\0\0\x02\0\x10\0"
                                             "data\0\0\x40\0\x34\x12",
                                             header_bytes + sizeof(int16_t)};
    std::size_t& consumed_;
    int64_t cursor_ = 0;
    bool fault_ = false;

  public:
    static constexpr int64_t length = header_bytes + pcm_bytes;

    explicit LongWaveSource(std::size_t& consumed) : consumed_(consumed) {}

    size_t read(void* destination, size_t size, size_t count) noexcept override {
        const auto available = static_cast<size_t>(length - cursor_);
        if (size == 0) {
            return 0;
        }
        const auto items = std::min(count, available / size);
        const auto bytes = items * size;
        auto* output = static_cast<uint8_t*>(destination);
        std::fill_n(output, bytes, uint8_t{0});
        const auto offset = static_cast<size_t>(cursor_);
        if (offset < prefix.size()) {
            std::memcpy(output, prefix.data() + offset, std::min(bytes, prefix.size() - offset));
        }
        cursor_ += static_cast<int64_t>(bytes);
        consumed_ += bytes;
        return items;
    }

    bool seek(int64_t offset, SeekOrigin origin) noexcept override {
        const auto base = origin == SeekOrigin::begin ? 0 : origin == SeekOrigin::current ? cursor_ : length;
        if (offset < -base || offset > length - base) {
            fault_ = true;
            return false;
        }
        cursor_ = base + offset;
        return true;
    }

    int64_t tell() noexcept override { return cursor_; }
    bool faulted() const noexcept override { return fault_; }
};

TEST_CASE("Opening and reading one frame leaves the long PCM payload unread" * doctest::test_suite("audio-streaming")) {
    std::size_t consumed = 0;
    auto opened = khaoz::audio::open_decoder("long.wav", std::make_unique<LongWaveSource>(consumed));
    REQUIRE(opened.decoder != nullptr);
    CHECK(consumed < static_cast<size_t>(LongWaveSource::length / 2));

    std::array<int16_t, 1> output{};
    const auto read = opened.decoder->read(output);
    REQUIRE(read.reason == KHAOZ_AUDIO_DECODE_NONE);
    CHECK(read.frames == 1);
    CHECK_FALSE(read.end);
    CHECK(output.front() == 0x1234);
    CHECK(consumed < static_cast<size_t>(LongWaveSource::length / 2));
}

} // namespace
