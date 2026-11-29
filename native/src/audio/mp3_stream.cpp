#include "mp3_stream.hpp"

#include <algorithm>
#include <array>
#include <cstring>
#include <optional>

namespace khaoz::audio {
namespace {

using Id3Header = std::array<uint8_t, 10>;
constexpr auto id3_header_size = static_cast<int64_t>(Id3Header{}.size());

std::optional<int64_t> id3_body_size(const Id3Header& header) noexcept {
    uint32_t size = 0;
    for (const auto byte : std::span(header).last<4>()) {
        if ((static_cast<unsigned>(byte) & 0x80u) != 0) {
            return std::nullopt;
        }
        size = (size << 7u) | static_cast<uint32_t>(byte);
    }
    return size;
}

int64_t leading_id3_end(AudioSource& source) noexcept {
    Id3Header header{};
    if (!source.seek(0, SeekOrigin::begin) || source.read(header.data(), 1, header.size()) != header.size() ||
        std::memcmp(header.data(), "ID3", 3) != 0) {
        return 0;
    }
    const auto size = id3_body_size(header);
    const bool has_footer = (static_cast<unsigned>(header[5]) & 0x10u) != 0;
    return size ? id3_header_size + *size + (has_footer ? id3_header_size : 0) : 0;
}

bool has_audio_boundary(AudioSource& source, int64_t end) noexcept {
    // Eight KiB holds several Layer III frames even at the maximum free-format frame size.
    constexpr int64_t window_size = 8192;
    const auto start = std::max(leading_id3_end(source), end - window_size);
    if (start >= end || !source.seek(start, SeekOrigin::begin)) {
        return false;
    }
    std::array<uint8_t, window_size> window{};
    const auto size = static_cast<size_t>(end - start);
    return source.read(window.data(), 1, size) == size && ends_on_mp3_frame(std::span(window).first(size));
}

std::optional<int64_t> id3v24_start(AudioSource& source, int64_t end) noexcept {
    constexpr int minimum_body_bytes = 11;
    if (end < 2 * id3_header_size + minimum_body_bytes) {
        return std::nullopt;
    }

    Id3Header footer{};
    if (!source.seek(end - id3_header_size, SeekOrigin::begin) ||
        source.read(footer.data(), 1, footer.size()) != footer.size() || std::memcmp(footer.data(), "3DI", 3) != 0 ||
        footer[3] != 4 || footer[4] == 0xff || (static_cast<unsigned>(footer[5]) & 0x1fu) != 0x10u) {
        return std::nullopt;
    }

    const auto body_bytes = id3_body_size(footer);
    if (!body_bytes || *body_bytes < minimum_body_bytes || *body_bytes > end - 2 * id3_header_size) {
        return std::nullopt;
    }

    const auto start = end - 2 * id3_header_size - *body_bytes;
    Id3Header header{};
    if (!source.seek(start, SeekOrigin::begin) || source.read(header.data(), 1, header.size()) != header.size() ||
        std::memcmp(header.data(), "ID3", 3) != 0 ||
        !std::ranges::equal(std::span(header).subspan<3>(), std::span(footer).subspan<3>())) {
        return std::nullopt;
    }
    return has_audio_boundary(source, start) ? std::optional{start} : std::nullopt;
}

uint32_t big_endian_value(std::span<const uint8_t> bytes) noexcept {
    uint32_t value = 0;
    for (const auto byte : bytes) {
        value = (value << 8u) | static_cast<uint32_t>(byte);
    }
    return value;
}

} // namespace

bool is_vbri_frame(std::span<const uint8_t> frame, uint64_t stream_bytes) noexcept {
    // NLayer locates the VBRI header 36 bytes into the first MPEG frame.
    constexpr size_t tag_offset = 36;
    constexpr size_t header_bytes = 26;
    constexpr uint32_t mpeg_header_bytes = 4;
    if (frame.size() < tag_offset + header_bytes || stream_bytes < frame.size() + mpeg_header_bytes) {
        return false;
    }

    const auto tag = frame.subspan<tag_offset>();
    if (std::memcmp(tag.data(), "VBRI", 4) != 0 || big_endian_value(tag.subspan<4, 2>()) != 1) {
        return false;
    }

    const auto bytes = big_endian_value(tag.subspan<10, 4>());
    const auto frames = big_endian_value(tag.subspan<14, 4>());
    if (frames == 0 || frames > bytes / mpeg_header_bytes || bytes > stream_bytes) {
        return false;
    }

    const auto entries = big_endian_value(tag.subspan<18, 2>());
    const auto scale = big_endian_value(tag.subspan<20, 2>());
    const auto entry_size = big_endian_value(tag.subspan<22, 2>());
    const auto frames_per_entry = big_endian_value(tag.subspan<24, 2>());
    return entries != 0 && scale != 0 && entry_size >= 1 && entry_size <= 4 &&
           entries <= (tag.size() - header_bytes) / entry_size && entries * frames_per_entry >= frames;
}

bool Mp3Stream::initialize() noexcept {
    if (!source_.seek(0, SeekOrigin::end)) {
        return false;
    }
    end_ = source_.tell();
    if (end_ < 0) {
        return false;
    }

    if (const auto start = id3v24_start(source_, end_)) {
        end_ = *start;
    } else {
        constexpr int id3v1_bytes = 128;
        std::array<char, 3> signature{};
        if (end_ >= id3v1_bytes && source_.seek(end_ - id3v1_bytes, SeekOrigin::begin) &&
            source_.read(signature.data(), 1, signature.size()) == signature.size() &&
            std::memcmp(signature.data(), "TAG", 3) == 0) {
            end_ = id3v24_start(source_, end_ - id3v1_bytes).value_or(end_);
        }
    }

    return !source_.faulted() && seek(0, SeekOrigin::begin);
}

size_t Mp3Stream::read(void* destination, size_t bytes) noexcept {
    const auto bounded = std::min<uint64_t>(bytes, static_cast<uint64_t>(end_ - cursor_));
    if (bounded == 0) {
        return 0;
    }
    const auto read = source_.read(destination, 1, static_cast<size_t>(bounded));
    cursor_ += static_cast<int64_t>(read);
    return read;
}

bool Mp3Stream::seek(int64_t offset, SeekOrigin origin) noexcept {
    const auto base = origin == SeekOrigin::begin ? start_ : origin == SeekOrigin::current ? cursor_ : end_;
    if (offset < start_ - base || offset > end_ - base) {
        return false;
    }
    const auto next = base + offset;
    if (!source_.seek(next, SeekOrigin::begin)) {
        return false;
    }
    cursor_ = next;
    return true;
}

} // namespace khaoz::audio
