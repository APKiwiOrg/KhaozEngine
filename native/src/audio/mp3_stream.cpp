#include "mp3_stream.hpp"

#include <algorithm>
#include <cstring>

namespace khaoz::audio {
namespace {

std::optional<size_t> leading_id3_size(std::span<const uint8_t> bytes) noexcept {
    constexpr size_t header_bytes = 10;
    if (bytes.size() < header_bytes || std::memcmp(bytes.data(), "ID3", 3) != 0 || bytes[3] < 2 || bytes[3] > 4 ||
        bytes[4] == 0xff) {
        return std::nullopt;
    }

    size_t body_bytes = 0;
    for (const auto byte : bytes.subspan<6, 4>()) {
        if ((static_cast<unsigned>(byte) & 0x80u) != 0) {
            return std::nullopt;
        }
        body_bytes = (body_bytes << 7u) | static_cast<size_t>(byte);
    }
    const bool footer = bytes[3] == 4 && (static_cast<unsigned>(bytes[5]) & 0x10u) != 0;
    return header_bytes + body_bytes + (footer ? header_bytes : 0);
}

uint32_t big_endian_u32(std::span<const uint8_t, 4> bytes) noexcept {
    uint32_t value = 0;
    for (const auto byte : bytes) {
        value = (value << 8u) | static_cast<uint32_t>(byte);
    }
    return value;
}

struct Mp3Counts {
    uint32_t frames = 0;
    uint32_t bytes = 0;
};

Mp3Counts xing_counts(std::span<const uint8_t> tag) noexcept {
    Mp3Counts counts;
    if (tag.size() < 8 || (std::memcmp(tag.data(), "Xing", 4) != 0 && std::memcmp(tag.data(), "Info", 4) != 0)) {
        return counts;
    }

    const auto flags = big_endian_u32(tag.subspan<4, 4>());
    const bool has_frames = (flags & 1u) != 0;
    if (has_frames && tag.size() >= 12) {
        counts.frames = big_endian_u32(tag.subspan<8, 4>());
    }
    const size_t byte_count_offset = has_frames ? 12 : 8;
    if ((flags & 2u) != 0 && tag.size() >= byte_count_offset + 4) {
        counts.bytes = big_endian_u32(tag.subspan(byte_count_offset).first<4>());
    }
    return counts;
}

struct FrameRunLength {
    size_t headers = 0;
    size_t complete = 0;
};

FrameRunLength measure_run(std::span<const uint8_t> window, const Mp3FrameHeader& first,
                           size_t free_format_bytes) noexcept {
    FrameRunLength length;
    auto header = first;
    for (;;) {
        ++length.headers;
        const auto size = header.frame_size(free_format_bytes);
        if (size == 0 || size > window.size()) {
            return length;
        }
        ++length.complete;
        window = window.subspan(size);
        if (window.size() < mp3_header_bytes) {
            return length;
        }
        const auto next = parse_mp3_header(window.first<mp3_header_bytes>());
        if (!next || !first.compatible_with(*next) || (next->unpadded_bytes == 0) != (first.unpadded_bytes == 0)) {
            return length;
        }
        header = *next;
    }
}

} // namespace

size_t Mp3FrameHeader::frame_size(size_t free_format_bytes) const noexcept {
    const auto unpadded = unpadded_bytes != 0 ? unpadded_bytes : free_format_bytes;
    return unpadded == 0 ? 0 : unpadded + padding;
}

bool Mp3FrameHeader::compatible_with(const Mp3FrameHeader& other) const noexcept {
    return version_layer == other.version_layer && sample_rate == other.sample_rate;
}

bool is_mp3_metadata_frame(const Mp3Frame& frame) noexcept {
    // FFmpeg reads the first frame's Xing/Info and VBRI headers at these MPEG offsets.
    const size_t xing_offset = mp3_header_bytes + frame.header.side_info_bytes;
    Mp3Counts counts;
    if (frame.bytes.size() >= xing_offset) {
        counts = xing_counts(frame.bytes.subspan(xing_offset));
    }

    constexpr size_t vbri_offset = mp3_header_bytes + 32;
    if (frame.bytes.size() >= vbri_offset + 18) {
        const auto tag = frame.bytes.subspan<vbri_offset>();
        if (std::memcmp(tag.data(), "VBRI", 4) == 0 && tag[4] == 0 && tag[5] == 1) {
            counts.bytes = big_endian_u32(tag.subspan<10, 4>());
            counts.frames = big_endian_u32(tag.subspan<14, 4>());
        }
    }
    return counts.frames != 0 || counts.bytes != 0;
}

std::span<const uint8_t> Mp3Stream::peek(size_t required) noexcept {
    if (end_ - cursor_ < required && !exhausted_) {
        // Reserve a full read beside the lookahead so resync does not refill for each candidate byte.
        if (buffer_.size() - end_ < lookahead_bytes) {
            end_ -= cursor_;
            std::memmove(buffer_.data(), buffer_.data() + cursor_, end_);
            cursor_ = 0;
        }
        const auto read = source_->read(buffer_.data() + end_, 1, lookahead_bytes);
        end_ += read;
        exhausted_ = read < lookahead_bytes || source_->faulted();
    }
    return std::span(buffer_).subspan(cursor_, end_ - cursor_);
}

std::span<const uint8_t> Mp3Stream::lookahead() noexcept {
    const auto bytes = peek(lookahead_bytes);
    return bytes.first(std::min(bytes.size(), lookahead_bytes));
}

std::optional<Mp3FrameHeader> Mp3Stream::header_at(size_t offset) noexcept {
    const auto bytes = peek(offset + mp3_header_bytes);
    if (bytes.size() < offset + mp3_header_bytes) {
        return std::nullopt;
    }
    return parse_mp3_header(bytes.subspan(offset).first<mp3_header_bytes>());
}

bool Mp3Stream::skip_leading_id3() noexcept {
    for (;;) {
        const auto bytes = peek(10);
        const auto size = leading_id3_size(bytes);
        if (!size) {
            return true;
        }
        if (*size <= bytes.size()) {
            cursor_ += *size;
        } else {
            if (exhausted_ || !source_->seek(static_cast<int64_t>(*size - bytes.size()), SeekOrigin::current)) {
                return false;
            }
            cursor_ = 0;
            end_ = 0;
        }
    }
}

bool Mp3Stream::find_free_format_size(const Mp3FrameHeader& candidate, SyncFrames count,
                                      const DecodeCancellation* cancellation) noexcept {
    const auto window = lookahead();
    const auto minimum = static_cast<size_t>(count);
    if (count == SyncFrames::search && free_format_bytes_ != 0 &&
        measure_run(window, candidate, free_format_bytes_).complete >= minimum) {
        return true;
    }

    size_t best_size = 0;
    size_t best_headers = 0;
    const auto first_size = mp3_header_bytes + candidate.side_info_bytes;
    for (size_t size = first_size; size < mp3_max_frame_bytes && size + candidate.padding < window.size(); ++size) {
        if (decode_cancelled(cancellation)) {
            return false;
        }
        const auto run = measure_run(window, candidate, size);
        const auto confirmed = count == SyncFrames::search ? run.complete : run.headers;
        if (confirmed >= minimum && run.headers >= best_headers) {
            best_size = size;
            best_headers = run.headers;
        }
    }
    if (best_size == 0) {
        return false;
    }
    free_format_bytes_ = best_size;
    return true;
}

std::optional<Mp3FrameHeader> Mp3Stream::find_frame_run(const DecodeCancellation* cancellation) noexcept {
    while (!decode_cancelled(cancellation)) {
        const auto bytes = peek(mp3_header_bytes);
        if (decode_cancelled(cancellation) || bytes.size() < mp3_header_bytes) {
            break;
        }
        const auto header = parse_mp3_header(bytes.first<mp3_header_bytes>());
        if (header && (format_.sample_rate == 0 || format_.compatible_with(*header))) {
            if (header->unpadded_bytes == 0) {
                if (find_free_format_size(*header, SyncFrames::search, cancellation)) {
                    return header;
                }
            } else if (measure_run(lookahead(), *header, 0).complete >= static_cast<size_t>(SyncFrames::search)) {
                free_format_bytes_ = 0;
                return header;
            }
        }
        ++cursor_;
    }
    return std::nullopt;
}

Mp3Frame Mp3Stream::first_frame() noexcept {
    std::optional<Mp3FrameHeader> header;
    if (skip_leading_id3()) {
        header = header_at(0);
        if (header && header->unpadded_bytes == 0 &&
            !find_free_format_size(*header, SyncFrames::anchored_free_format)) {
            header.reset();
        }
        if (!header) {
            header = find_frame_run();
        }
    }
    if (!header) {
        return {.reason = source_->faulted() ? KHAOZ_AUDIO_DECODE_IO_FAULT : KHAOZ_AUDIO_DECODE_MALFORMED_DATA};
    }
    format_ = *header;
    return next_frame();
}

Mp3Frame Mp3Stream::next_frame(const DecodeCancellation* cancellation) noexcept {
    if (decode_cancelled(cancellation)) {
        return {};
    }
    auto header = header_at(0);
    if (decode_cancelled(cancellation)) {
        return {};
    }
    if (!header || !format_.compatible_with(*header) ||
        (header->frame_size(free_format_bytes_) == 0 &&
         !find_free_format_size(*header, SyncFrames::anchored_free_format, cancellation))) {
        header = find_frame_run(cancellation);
    }
    if (decode_cancelled(cancellation)) {
        return {};
    }
    if (!header) {
        return {.reason = source_->faulted() ? KHAOZ_AUDIO_DECODE_IO_FAULT : KHAOZ_AUDIO_DECODE_NONE};
    }

    const auto length = header->frame_size(free_format_bytes_);
    const auto bytes = peek(length);
    if (bytes.size() < length) {
        return {.reason = source_->faulted() ? KHAOZ_AUDIO_DECODE_IO_FAULT : KHAOZ_AUDIO_DECODE_MALFORMED_DATA};
    }

    cursor_ += length;
    return {bytes.first(length), *header};
}

} // namespace khaoz::audio
