#include "mp3_stream.hpp"

#include <algorithm>
#include <array>
#include <cstring>
#include <optional>

namespace khaoz::audio {
namespace {

std::optional<int64_t> id3v24_start(AudioSource& source, int64_t end) noexcept {
    constexpr int64_t tag_end_bytes = 10;
    constexpr int minimum_body_bytes = 11;
    if (end < 2 * tag_end_bytes + minimum_body_bytes) {
        return std::nullopt;
    }

    std::array<uint8_t, tag_end_bytes> footer{};
    if (!source.seek(end - tag_end_bytes, SeekOrigin::begin) ||
        source.read(footer.data(), 1, footer.size()) != footer.size() || std::memcmp(footer.data(), "3DI", 3) != 0 ||
        footer[3] != 4 || footer[4] == 0xff || (static_cast<unsigned>(footer[5]) & 0x1fu) != 0x10u) {
        return std::nullopt;
    }

    uint32_t body_size = 0;
    for (const auto byte : std::span(footer).last<4>()) {
        if ((static_cast<unsigned>(byte) & 0x80u) != 0) {
            return std::nullopt;
        }
        body_size = (body_size << 7u) | static_cast<uint32_t>(byte);
    }
    const auto body_bytes = static_cast<int64_t>(body_size);
    if (body_bytes < minimum_body_bytes || body_bytes > end - 2 * tag_end_bytes) {
        return std::nullopt;
    }

    const auto start = end - 2 * tag_end_bytes - body_bytes;
    std::array<uint8_t, tag_end_bytes> header{};
    if (!source.seek(start, SeekOrigin::begin) || source.read(header.data(), 1, header.size()) != header.size() ||
        std::memcmp(header.data(), "ID3", 3) != 0 ||
        !std::ranges::equal(std::span(header).subspan<3>(), std::span(footer).subspan<3>())) {
        return std::nullopt;
    }
    return start;
}

size_t big_endian_u16(std::span<const uint8_t, 2> bytes) noexcept {
    return (static_cast<size_t>(bytes[0]) << 8u) | static_cast<size_t>(bytes[1]);
}

} // namespace

bool is_vbri_frame(std::span<const uint8_t> frame) noexcept {
    // NLayer locates the VBRI header 36 bytes into the first MPEG frame.
    constexpr size_t tag_offset = 36;
    constexpr size_t header_bytes = 26;
    if (frame.size() < tag_offset + header_bytes) {
        return false;
    }
    const auto tag = frame.subspan<tag_offset>();
    return std::memcmp(tag.data(), "VBRI", 4) == 0 &&
           big_endian_u16(tag.subspan<18, 2>()) * big_endian_u16(tag.subspan<22, 2>()) <= tag.size() - header_bytes;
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
