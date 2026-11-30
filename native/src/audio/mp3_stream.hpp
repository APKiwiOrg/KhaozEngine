#pragma once

#include "audio_file.hpp"
#include "decode_cancellation.hpp"

#include <array>
#include <optional>
#include <span>

namespace khaoz::audio {

inline constexpr size_t mp3_header_bytes = 4;
inline constexpr size_t mp3_max_frame_bytes = 2305;

struct Mp3FrameHeader {
    uint8_t version_layer = 0;
    uint32_t sample_rate = 0;
    uint32_t channels = 0;
    size_t side_info_bytes = 0;
    size_t unpadded_bytes = 0;
    size_t padding = 0;

    size_t frame_size(size_t free_format_bytes) const noexcept;
    bool compatible_with(const Mp3FrameHeader& other) const noexcept;
};

std::optional<Mp3FrameHeader> parse_mp3_header(std::span<const uint8_t, mp3_header_bytes> bytes) noexcept;

struct Mp3Frame {
    std::span<const uint8_t> bytes{};
    Mp3FrameHeader header{};
    khaoz_audio_decode_reason_code reason = KHAOZ_AUDIO_DECODE_NONE;
};

bool is_mp3_metadata_frame(const Mp3Frame& frame) noexcept;

class Mp3Stream {
    enum class SyncFrames : uint8_t { anchored_free_format = 3, search = 4 };
    static constexpr size_t lookahead_bytes = static_cast<size_t>(SyncFrames::search) * mp3_max_frame_bytes;
    std::unique_ptr<AudioSource> source_;
    std::array<uint8_t, 2 * lookahead_bytes> buffer_{};
    size_t cursor_ = 0;
    size_t end_ = 0;
    bool exhausted_ = false;
    size_t free_format_bytes_ = 0;
    Mp3FrameHeader format_{};

    std::span<const uint8_t> peek(size_t required) noexcept;
    std::span<const uint8_t> lookahead() noexcept;
    std::optional<Mp3FrameHeader> header_at(size_t offset) noexcept;
    bool skip_leading_id3() noexcept;
    bool find_free_format_size(const Mp3FrameHeader& candidate, SyncFrames count,
                               const DecodeCancellation* cancellation = nullptr) noexcept;
    std::optional<Mp3FrameHeader> find_frame_run(const DecodeCancellation* cancellation = nullptr) noexcept;

  public:
    explicit Mp3Stream(std::unique_ptr<AudioSource> source) : source_(std::move(source)) {}

    Mp3Frame first_frame() noexcept;
    Mp3Frame next_frame(const DecodeCancellation* cancellation = nullptr) noexcept;
};

} // namespace khaoz::audio
