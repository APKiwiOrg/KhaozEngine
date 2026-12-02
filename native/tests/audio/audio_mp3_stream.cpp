#include <doctest/doctest.h>

#include "audio/mp3_stream.hpp"

#include <algorithm>
#include <cstring>
#include <limits>
#include <vector>

namespace {

using namespace khaoz::audio;

constexpr std::array<uint8_t, 4> frame_header{0xff, 0xfb, 0x50, 0xc0};
constexpr size_t frame_bytes = 208;
constexpr size_t prefix_frames = 5;
constexpr size_t suffix_frames = 4;
constexpr size_t prefix_end = prefix_frames * frame_bytes;

struct SourceLayout {
    size_t suffix_start;
    size_t length;
    size_t readable;
    size_t read_budget = std::numeric_limits<size_t>::max();
};

class FramedSource final : public AudioSource {
    std::vector<uint8_t> bytes_;
    size_t offset_ = 0;
    size_t readable_;
    size_t remaining_reads_;
    bool fault_ = false;

  public:
    explicit FramedSource(const SourceLayout& layout)
        : bytes_(layout.length), readable_(layout.readable), remaining_reads_(layout.read_budget) {
        for (size_t frame = 0; frame < prefix_frames; ++frame) {
            insert(frame * frame_bytes);
        }
        for (size_t frame = 0; frame < suffix_frames; ++frame) {
            insert(layout.suffix_start + frame * frame_bytes);
        }
    }

    void insert(size_t offset) { std::memcpy(bytes_.data() + offset, frame_header.data(), frame_header.size()); }

    size_t read(void* destination, size_t size, size_t count) noexcept override {
        if (remaining_reads_ == 0) {
            fault_ = true;
            return 0;
        }
        --remaining_reads_;
        const auto items = std::min(count, (readable_ - offset_) / size);
        const auto transferred = items * size;
        std::memcpy(destination, bytes_.data() + offset_, transferred);
        offset_ += transferred;
        fault_ |= items < count && readable_ < bytes_.size();
        return items;
    }

    bool seek(int64_t, SeekOrigin) noexcept override { return false; }
    int64_t tell() noexcept override { return static_cast<int64_t>(offset_); }
    bool faulted() const noexcept override { return fault_; }
};

void expect_complete_chain(Mp3Stream& stream, khaoz_audio_decode_reason_code terminal) {
    auto frame = stream.first_frame();
    for (size_t i = 0; i < prefix_frames + suffix_frames; ++i) {
        REQUIRE(frame.bytes.size() == frame_bytes);
        REQUIRE(frame.reason == KHAOZ_AUDIO_DECODE_NONE);
        frame = stream.next_frame();
    }
    CHECK(frame.bytes.empty());
    CHECK(frame.reason == terminal);
}

TEST_CASE("MP3 drains complete buffered frames before a subsequent I/O fault" * doctest::test_suite("audio-mp3")) {
    constexpr size_t fault_after = 4 * mp3_max_frame_bytes;
    Mp3Stream stream(std::make_unique<FramedSource>(
        SourceLayout{.suffix_start = prefix_end + 1, .length = fault_after + 100, .readable = fault_after}));
    expect_complete_chain(stream, KHAOZ_AUDIO_DECODE_IO_FAULT);
}

TEST_CASE("MP3 resync batches reads across a gap with sync lookalikes" * doctest::test_suite("audio-mp3")) {
    constexpr size_t suffix_start = prefix_end + 16384 + 1;
    constexpr size_t total_bytes = suffix_start + suffix_frames * frame_bytes;
    auto source = std::make_unique<FramedSource>(
        SourceLayout{.suffix_start = suffix_start, .length = total_bytes, .readable = total_bytes, .read_budget = 2});
    for (size_t offset = prefix_end + 1; offset + frame_bytes < suffix_start; offset += 80) {
        source->insert(offset);
    }
    Mp3Stream stream(std::move(source));
    expect_complete_chain(stream, KHAOZ_AUDIO_DECODE_NONE);
}

} // namespace
